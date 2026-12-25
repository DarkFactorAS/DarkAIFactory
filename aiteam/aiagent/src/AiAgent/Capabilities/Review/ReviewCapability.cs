using AiAgent.Core;
using AiAgent.Metrics;
using AiAgent.LanguageModel;
using AiAgent.GitHub;
using AiAgent.Repositories;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Review;

/// <summary>
/// Handles unresolved review comments on the tracked pull requests (agent_pull_requests) in the agent's projects,
/// whichever agent opened them: runs the runner in
/// 'review' mode, accepts only changes to cited files, builds and tests, and pushes without force.
/// The number of attempts per comment is limited and recorded in agent_review_attempts.
/// </summary>
public sealed class ReviewCapability(
    ReviewOptions options,
    IAgentPullRequestRepository pullRequests,
    IReviewAttemptStore attempts,
    IGitRunner gitRunner,
    RunnerClient runnerClient,
    HttpMessageHandler? gitHubHandler = null,
    Uri? gitHubApiUrl = null,
    Func<ITaskTracker>? createTaskTracker = null,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null,
    IAgentPlanRepository? plans = null,
    Func<string, bool>? isAutoMergeEnabled = null,
    Func<string, bool>? isReviewEnabled = null,
    Func<string, bool>? isSubTaskReviewEnabled = null,
    Func<TimeSpan>? copilotReviewTimeout = null,
    Func<DateTime>? utcNow = null) : IAgentCapability
{
    private const string Category = "Review";
    internal const string ReadyToMergeLabel = "aiagent-ready-to-merge";
    internal const string NeedsCloserLookLabel = "aiagent-needs-closer-look";
    internal const string AutoMergeEnqueuedLabel = "aiagent-auto-merge-enqueued";
    internal const string ReviewStuckLabel = AiTeam.Tasks.TaskWaiting.ReviewStuckFlag;

    public AgentCapabilityKind Kind => AgentCapabilityKind.Review;

    private static string ProjectKeyOf(string issueKey)
    {
        var dash = issueKey.LastIndexOf('-');
        return dash > 0 ? issueKey[..dash] : issueKey;
    }

    /// <summary>The stored state for a GitHub state of MERGED or CLOSED; null for OPEN or unknown values.</summary>
    internal static PullRequestState? TerminalStateOf(string githubState) =>
        githubState.ToUpperInvariant() switch
        {
            "MERGED" => PullRequestState.Merged,
            "CLOSED" => PullRequestState.Closed,
            _ => null
        };

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        // GitHub review OFF does not stop the cycle: reviews are still requested and fixed; it only stops
        // review results from blocking the merge (see LogIfReadyToMergeAsync).
        // Every tracked pull request in the agent's projects, not only the ones this agent opened: with separate
        // agents the builder opens the pull request and the reviewer fixes its comments. The per-issue claim keeps
        // two reviewers off the same pull request.
        // Only open rows are polled on GitHub; merged and closed rows (agent_pull_requests.state) are terminal.
        bool InAgentProjects(StoredAgentPullRequest stored) => context.ProjectKeys.Contains(
            ProjectKeyOf(stored.PullRequest.JiraKey), StringComparer.OrdinalIgnoreCase);
        var tracked = pullRequests.GetAllOpenStored().Where(InAgentProjects).ToList();

        using var client = new ReviewGitHubClient(
            options.RepositoryToken, options.ReviewerLogin, options.MaxAttempts, attempts, gitHubHandler, gitHubApiUrl);
        if (tracked.Count == 0)
        {
            return;
        }

        // One GitHub call per open row, as before; the state it reports also marks rows that are now terminal.
        var states = await client.ListPullRequestStatesAsync(tracked, cancellationToken);
        var open = new List<StoredAgentPullRequest>();
        var closedNow = new List<StoredAgentPullRequest>();
        foreach (var pullRequest in tracked)
        {
            var githubState = states[pullRequest.Id];
            if (string.Equals(githubState, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                open.Add(pullRequest);
            }
            else if (TerminalStateOf(githubState) is not null)
            {
                closedNow.Add(pullRequest);
            }
        }

        // Review-stuck state per task key, collected over the cycle and applied once at the end, so a task with
        // several pull requests is judged on all of them together.
        var stuckScans = new Dictionary<string, ReviewStuckScan>(StringComparer.OrdinalIgnoreCase);
        var scannedPullRequests = new HashSet<long>();
        try
        {
            await ReviewOpenPullRequestsAsync(context, client, open, stuckScans, scannedPullRequests, cancellationToken);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                var synchronized = await SyncReviewStuckLabelsAsync(open, closedNow, stuckScans, scannedPullRequests, cancellationToken);
                foreach (var closed in closedNow.Where(pr => synchronized.Contains(pr.PullRequest.JiraKey)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var githubState = states[closed.Id];
                    pullRequests.MarkState(closed.Id, TerminalStateOf(githubState)!.Value);
                    Log($"PR #{closed.PullRequest.PullRequestNumber}: {closed.PullRequest.JiraKey} is {githubState.ToLowerInvariant()}; no longer polled.");
                }
            }
        }
    }

    private async Task ReviewOpenPullRequestsAsync(
        AgentContext context, ReviewGitHubClient client, IReadOnlyList<StoredAgentPullRequest> open,
        Dictionary<string, ReviewStuckScan> stuckScans, HashSet<long> scannedPullRequests,
        CancellationToken cancellationToken)
    {
        foreach (var pullRequest in open)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var claim = context.ClaimLock.TryAcquire(context.AgentId, pullRequest.PullRequest.JiraKey);
            if (claim is null)
            {
                Log($"PR #{pullRequest.PullRequest.PullRequestNumber}: {pullRequest.PullRequest.JiraKey} is claimed elsewhere; skipping.");
                continue;
            }

            await TrySyncCloserLookLabelAsync(client, pullRequest, cancellationToken);
            var scan = await client.ScanCommentsAsync(pullRequest, cancellationToken);
            LogScan(pullRequest, scan);
            stuckScans[pullRequest.PullRequest.JiraKey] = stuckScans.TryGetValue(pullRequest.PullRequest.JiraKey, out var seen)
                ? seen.Add(pullRequest.PullRequest, scan.FailedComments)
                : ReviewStuckScan.Empty.Add(pullRequest.PullRequest, scan.FailedComments);
            scannedPullRequests.Add(pullRequest.Id);
            if (scan.Actionable.Count == 0)
            {
                // Review comments come first: fixing them pushes a new head and CI runs again anyway. With none left,
                // a red build is diagnosed and, when it is a code error, fixed.
                CiOutcome ci;
                try
                {
                    ci = await HandleCiAsync(context, client, pullRequest, cancellationToken);
                }
                catch (RunnerBusyException)
                {
                    Log("The runner is busy; retrying in the next cycle.");
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // The CI state is unknown, so the review-stuck flag of this task is left as it is.
                    scannedPullRequests.Remove(pullRequest.Id);
                    AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                        $"PR #{pullRequest.PullRequest.PullRequestNumber}: could not check the CI builds: {exception.Message}");
                    ci = CiOutcome.Nothing;
                }

                if (ci.StuckDiagnosis is { } diagnosis)
                {
                    stuckScans[pullRequest.PullRequest.JiraKey] =
                        stuckScans[pullRequest.PullRequest.JiraKey].AddCi(pullRequest.PullRequest, diagnosis);
                }

                if (!ci.Pushed)
                {
                    await LogIfReadyToMergeAsync(client, pullRequest, 0, cancellationToken);
                }

                continue;
            }

            await TryUpdateReadinessLabelAsync(pullRequest.PullRequest.JiraKey, false, cancellationToken);
            try
            {
                int? failedCount = null;
                await (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance)
                    .Bind(context, Kind)(pullRequest.PullRequest.JiraKey, async run =>
                    {
                        failedCount = await FixPullRequestAsync(
                            context, client, pullRequest, scan.Actionable, scan.ThreadMembers, run, cancellationToken);
                    });
                if (failedCount is { } completedFailedCount)
                {
                    await LogIfReadyToMergeAsync(client, pullRequest, completedFailedCount, cancellationToken);
                }
            }
            catch (RunnerBusyException)
            {
                Log("The runner is busy; retrying in the next cycle.");
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, Category,
                    $"PR #{pullRequest.PullRequest.PullRequestNumber}: review cycle failed: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// A pull request is ready to merge when no review thread is unresolved, no fix failed, and it either
    /// received at least one review comment thread, the reviewer left the approval phrase, or a comment said it
    /// "Needs a closer look" (DFAI-647: that is a review verdict too; the dashboard then offers Force Merge, while
    /// <see cref="AutoMergePolicy.BlockReason"/> keeps such a pull request without threads or approval from being
    /// merged automatically). When GitHub review is turned off (<paramref name="reviewEnabled"/> false), review
    /// results never block: the pull request is always ready as far as the review is concerned.
    /// </summary>
    internal static bool IsReadyToMerge(
        int totalThreads, int unresolvedThreads, int failedCount, bool reviewerApproved = false,
        bool closerLookRequested = false, bool reviewEnabled = true) =>
        !reviewEnabled || unresolvedThreads == 0 && failedCount == 0 && (totalThreads > 0 || reviewerApproved || closerLookRequested);

    /// <summary>
    /// A pull request may be considered for automatic merge when no review thread is unresolved and no fix
    /// failed. Unlike <see cref="IsReadyToMerge"/>, it does not require a review thread: an approved pull
    /// request without threads is still eligible, and <see cref="AutoMergePolicy.BlockReason"/> decides the rest.
    /// When GitHub review is turned off (<paramref name="reviewEnabled"/> false), every pull request is a candidate.
    /// </summary>
    internal static bool IsMergeCandidate(int unresolvedThreads, int failedCount, bool reviewEnabled = true) =>
        !reviewEnabled || unresolvedThreads == 0 && failedCount == 0;

    private async Task TrySyncCloserLookLabelAsync(
        ReviewGitHubClient client, StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var issueKey = pullRequest.PullRequest.JiraKey;
        try
        {
            if (createTaskTracker is null)
            {
                return;
            }

            var needsLook = await client.HasCloserLookCommentAsync(pullRequest, cancellationToken);
            var jira = createTaskTracker();
            try
            {
                await SetCloserLookLabelAsync(jira, issueKey, needsLook, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{issueKey}: could not update the closer-look flag: {exception.Message}");
        }
    }

    /// <summary>
    /// Records a successful automatic enqueue without issuing a manual merge request. A Jira failure is logged only.
    /// </summary>
    private async Task TryAddAutoMergeEnqueuedLabelAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        try
        {
            if (createTaskTracker is null ||
                string.Equals(options.MergeRequestedLabel?.Trim(), AutoMergeEnqueuedLabel, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var jira = createTaskTracker();
            try
            {
                await jira.AddLabelAsync(pullRequest.PullRequest.JiraKey, AutoMergeEnqueuedLabel, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pullRequest.PullRequest.JiraKey}: could not add the auto-merge-enqueued label: {exception.Message}");
        }
    }

    /// <summary>The Copilot review timeout; off (zero) when not wired or when the loader throws.</summary>
    private TimeSpan GetCopilotReviewTimeout()
    {
        if (copilotReviewTimeout is null)
        {
            return TimeSpan.Zero;
        }

        try
        {
            return copilotReviewTimeout();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"could not read the Copilot review timeout; the timeout is off: {exception.Message}");
            return TimeSpan.Zero;
        }
    }

    private async Task<bool> IsReviewTimedOutAsync(
        ReviewGitHubClient client, StoredAgentPullRequest pullRequest, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var key = pullRequest.PullRequest.JiraKey;
        try
        {
            if (createTaskTracker is null)
            {
                return false;
            }

            TrackedIssue issue;
            var jira = createTaskTracker();
            try
            {
                issue = await jira.GetIssueAsync(key, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }

            if (!string.Equals(issue.StatusName, TaskFlowSteps.InReview, StringComparison.OrdinalIgnoreCase)
                || issue.StepEnteredAt is not { } entered
                || (utcNow ?? (() => DateTime.UtcNow))() - entered <= timeout)
            {
                return false;
            }

            return !await client.HasReviewerActivityAsync(pullRequest, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{key}: could not check the Copilot review timeout: {exception.Message}");
            return false;
        }
    }

    private Task TryCommentReviewTimeoutAsync(
        StoredAgentPullRequest pullRequest, bool queued, int minutes, CancellationToken cancellationToken) =>
        PostReviewTimeoutCommentsAsync(
            createTaskTracker, pullRequest.PullRequest, queued, options.MergeMethod, minutes, cancellationToken);

    /// <summary>
    /// Posts the review-timeout comments: one on the sub-task and one on its parent. Each failure is logged only.
    /// </summary>
    internal static async Task PostReviewTimeoutCommentsAsync(
        Func<ITaskTracker>? createTaskTracker, AgentPullRequestRecord pr, bool queued,
        string mergeMethod, int minutes, CancellationToken cancellationToken)
    {
        if (createTaskTracker is null)
        {
            return;
        }

        var n = pr.PullRequestNumber;
        var subText = queued
            ? $"Pull request #{n} ({pr.PullRequestUrl}) was added to the merge queue automatically because the code review timed out: Copilot did not review or comment within {minutes} minutes. GitHub merges it when the queue checks pass."
            : $"Pull request #{n} ({pr.PullRequestUrl}) was merged automatically ({mergeMethod}) because the code review timed out: Copilot did not review or comment within {minutes} minutes.";
        var parentText = queued
            ? $"Sub-task {pr.JiraKey} (PR #{n}) was added to the merge queue; the code review timed out after {minutes} minutes."
            : $"Sub-task {pr.JiraKey} (PR #{n}) was merged; the code review timed out after {minutes} minutes.";

        try
        {
            var jira = createTaskTracker();
            try
            {
                await jira.AddCommentAsync(pr.JiraKey, subText, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pr.JiraKey}: could not comment on the review-timeout merge: {exception.Message}");
        }

        try
        {
            var jira = createTaskTracker();
            try
            {
                var parentKey = (await jira.GetIssueAsync(pr.JiraKey, cancellationToken)).ParentKey;
                if (!string.IsNullOrEmpty(parentKey))
                {
                    await jira.AddCommentAsync(parentKey, parentText, cancellationToken);
                }
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pr.JiraKey}: could not comment on the parent about the review-timeout merge: {exception.Message}");
        }
    }

    private Task TryCommentAutoMergedAsync(
        StoredAgentPullRequest pullRequest, bool queued, CancellationToken cancellationToken, bool subTask = false) =>
        PostAutoMergeCommentAsync(
            createTaskTracker, pullRequest.PullRequest, queued, options.MergeMethod, cancellationToken, subTask);

    /// <summary>
    /// Posts a separate Jira comment saying the agent merged (or queued) the pull request automatically.
    /// A Jira failure is logged only; it never undoes or masks the merge.
    /// </summary>
    internal static async Task PostAutoMergeCommentAsync(
        Func<ITaskTracker>? createTaskTracker, AgentPullRequestRecord pullRequest, bool queued,
        string mergeMethod, CancellationToken cancellationToken, bool subTask = false)
    {
        try
        {
            if (createTaskTracker is null)
            {
                return;
            }

            var reasonText = subTask
                ? "because it is a sub-task pull request, which is merged into the parent branch as soon as it is ready"
                : "because the auto-merge setting of the project is on";
            var text = queued
                ? $"Pull request #{pullRequest.PullRequestNumber} ({pullRequest.PullRequestUrl}) was added to the merge queue automatically " +
                  reasonText + ". GitHub merges it when the queue checks pass."
                : $"Pull request #{pullRequest.PullRequestNumber} ({pullRequest.PullRequestUrl}) was merged automatically ({mergeMethod}) " +
                  reasonText + ".";
            var jira = createTaskTracker();
            try
            {
                await jira.AddCommentAsync(pullRequest.JiraKey, text, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pullRequest.JiraKey}: could not comment on the automatic merge: {exception.Message}");
        }
    }

    private async Task TryUpdateReadinessLabelAsync(string issueKey, bool ready, CancellationToken cancellationToken)
    {
        try
        {
            if (createTaskTracker is null)
            {
                return;
            }

            var jira = createTaskTracker();
            try
            {
                await SetReadinessLabelAsync(jira, issueKey, ready, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{issueKey}: could not update the merge-readiness flag: {exception.Message}");
        }
    }

    /// <summary>
    /// DFAI-272: a pull request is only merged automatically when its issue never needed human approval or
    /// clarification. Fails closed when the planning record is missing or cannot be read.
    /// </summary>
    internal static string? HumanGatedReason(IAgentPlanRepository? plans, string issueKey)
    {
        if (plans is null)
        {
            return "the planning record is not available, so the task is assumed to have needed human approval";
        }

        try
        {
            return plans.IsHumanGated(issueKey) switch
            {
                false => null,
                true => "the task needed human approval or clarification during triage",
                null => $"{issueKey} has no planning record, so the task is assumed to have needed human approval"
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return $"the planning record could not be read ({exception.Message})";
        }
    }

    private async Task LogIfReadyToMergeAsync(
        ReviewGitHubClient client, StoredAgentPullRequest pullRequest, int failedCount,
        CancellationToken cancellationToken)
    {
        // Read the head before counting so the counts can be tied to the commit they were checked against.
        var projectAutoMerge = IsAutoMergeEnabled(pullRequest.PullRequest.JiraKey);
        string? checkedHead = null;
        var isSubTaskPr = false;
        try
        {
            var (_, baseBranch, sha) = await client.GetBranchesAsync(pullRequest, cancellationToken);
            checkedHead = sha;
            isSubTaskPr = AutoMergePolicy.IsSubTaskPullRequest(baseBranch);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (projectAutoMerge)
            {
                throw;
            }

            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pullRequest.PullRequest.JiraKey}: could not read the pull request branches: {exception.Message}");
        }

        // Sub-task pull requests are always merged when ready, whatever the project setting says.
        var autoMergeEnabled = projectAutoMerge || isSubTaskPr;
        // Main-task pull requests follow the project's review setting; sub-task pull requests also need the sub-task setting.
        var key = pullRequest.PullRequest.JiraKey;
        var reviewEnabled = isSubTaskPr ? IsReviewEnabled(key) && IsSubTaskReviewEnabled(key) : IsReviewEnabled(key);
        var counts = await client.CountThreadsAsync(pullRequest, cancellationToken);
        if (counts is not { } threads)
        {
            return;
        }

        var prefix = $"PR #{pullRequest.PullRequest.PullRequestNumber} ({pullRequest.PullRequest.JiraKey})";
        if (!reviewEnabled)
        {
            Log(isSubTaskPr
                ? $"{prefix}: GitHub review for sub-task pull requests is turned off; review comments do not block the merge."
                : $"{prefix}: GitHub review is turned off; review comments do not block the merge.");
        }

        var reviewTimedOut = false;
        var timeout = isSubTaskPr && reviewEnabled ? GetCopilotReviewTimeout() : TimeSpan.Zero;
        if (timeout > TimeSpan.Zero && threads.Total == 0)
        {
            reviewTimedOut = await IsReviewTimedOutAsync(client, pullRequest, timeout, cancellationToken);
        }

        var timeoutMinutes = (int)timeout.TotalMinutes;
        if (reviewTimedOut)
        {
            Log($"{prefix}: no Copilot review after {timeoutMinutes} minutes in InReview; the review requirement is skipped.");
        }

        var effectiveReviewEnabled = reviewEnabled && !reviewTimedOut;
        var candidate = IsMergeCandidate(threads.Unresolved, failedCount, effectiveReviewEnabled);
        var readyToMerge = IsReadyToMerge(threads.Total, threads.Unresolved, failedCount, reviewEnabled: effectiveReviewEnabled);
        PullRequestMergeInfo? info = null;
        if (candidate && autoMergeEnabled)
        {
            try
            {
                info = await client.GetMergeInfoAsync(pullRequest, options.ApprovalPhrase, cancellationToken);
                if (effectiveReviewEnabled
                    && info.ReviewerApproved
                    && !await IsLatestReviewerReviewApprovalAsync(pullRequest, cancellationToken))
                {
                    info = info with { ReviewerApproved = false };
                }

                readyToMerge = IsReadyToMerge(threads.Total, threads.Unresolved, failedCount, info.ReviewerApproved, reviewEnabled: effectiveReviewEnabled);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{prefix}: automatic merge failed: {exception.Message}");
            }
        }
        else if (candidate && !readyToMerge)
        {
            try
            {
                var approved = await client.HasReviewerApprovalAsync(pullRequest, options.ApprovalPhrase, cancellationToken)
                    && await IsLatestReviewerReviewApprovalAsync(pullRequest, cancellationToken);
                readyToMerge = IsReadyToMerge(threads.Total, threads.Unresolved, failedCount, approved, reviewEnabled: effectiveReviewEnabled);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{prefix}: could not check the reviewer approval: {exception.Message}");
            }
        }

        // DFAI-647: without threads or approval, a "Needs a closer look" comment still makes the PR ready, so the
        // dashboard shows Force Merge instead of leaving the PR with neither a Merge button nor an automatic merge.
        var closerLookRequested = false;
        if (candidate && !readyToMerge)
        {
            try
            {
                closerLookRequested = await client.HasCloserLookCommentAsync(pullRequest, cancellationToken);
                readyToMerge = IsReadyToMerge(threads.Total, threads.Unresolved, failedCount, closerLookRequested: closerLookRequested, reviewEnabled: effectiveReviewEnabled);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{prefix}: could not check for a closer-look comment: {exception.Message}");
            }
        }

        await TryUpdateReadinessLabelAsync(pullRequest.PullRequest.JiraKey, readyToMerge, cancellationToken);

        // The dashboard shows the stored reason next to the Merge button, so it is only kept while the PR is ready.
        Task Blocked(string? reason) => TrySetAutoMergeBlockedAsync(pullRequest, readyToMerge ? reason : null, cancellationToken);

        if (!candidate)
        {
            await Blocked(null);
            return;
        }

        if (readyToMerge)
        {
            Log($"{prefix} is ready to be merged: all review comments are resolved.");
        }

        if (!autoMergeEnabled)
        {
            await Blocked(AutoMergeDisabledReason);
            return;
        }

        if (info is null)
        {
            return;
        }

        try
        {
            if (string.IsNullOrEmpty(checkedHead)
                || !string.Equals(checkedHead, info.HeadSha, StringComparison.OrdinalIgnoreCase))
            {
                Log($"{prefix}: not merged automatically: the head changed while review threads were checked; retrying in the next cycle.");
                return;
            }

            if (AutoMergePolicy.IsSubTaskPullRequest(info.BaseBranch) != isSubTaskPr)
            {
                Log($"{prefix}: not merged automatically: the base branch changed while review threads were checked; retrying in the next cycle.");
                return;
            }

            if (info.BehindBy > 0 && !info.IsDraft && (!effectiveReviewEnabled || info.ReviewerApproved || threads.Total > 0))
            {
                await client.UpdateBranchAsync(pullRequest, info.HeadSha, cancellationToken);
                Log($"{prefix}: branch was {info.BehindBy} commit(s) behind '{info.BaseBranch}'; updated it. Merging after the builds are green.");
                await Blocked($"the branch was behind '{info.BaseBranch}' and was updated; it is merged once the builds are green");
                return;
            }

            var gatedReason = isSubTaskPr ? null : HumanGatedReason(plans, pullRequest.PullRequest.JiraKey);
            if (gatedReason is not null)
            {
                Log($"{prefix}: not merged automatically: {gatedReason}.");
                await Blocked(gatedReason);
                return;
            }

            if (info.InMergeQueue)
            {
                // Re-apply the label every cycle while queued, so a transient failure after enqueue is retried.
                await TryAddAutoMergeEnqueuedLabelAsync(pullRequest, cancellationToken);
            }

            var reason = AutoMergePolicy.BlockReason(
                info, threads.Total, threads.Unresolved, failedCount, options.AgentCodePaths, closerLookRequested, effectiveReviewEnabled);
            if (reason is not null)
            {
                Log($"{prefix}: not merged automatically: {reason}.");
                await Blocked(reason);
                return;
            }

            if (info.MergeQueueRequired)
            {
                await client.EnqueueAsync(pullRequest, info.NodeId, info.HeadSha, cancellationToken);
                Log($"{prefix} was added to the merge queue automatically.");
                await (reviewTimedOut
                    ? TryCommentReviewTimeoutAsync(pullRequest, true, timeoutMinutes, cancellationToken)
                    : TryCommentAutoMergedAsync(pullRequest, true, cancellationToken, isSubTaskPr));
                await TryAddAutoMergeEnqueuedLabelAsync(pullRequest, cancellationToken);
                await Blocked(null);
                return;
            }

            await client.MergeAsync(pullRequest, info.HeadSha, options.MergeMethod, cancellationToken);
            Log($"{prefix} was merged automatically ({options.MergeMethod}).");
            await (reviewTimedOut
                ? TryCommentReviewTimeoutAsync(pullRequest, false, timeoutMinutes, cancellationToken)
                : TryCommentAutoMergedAsync(pullRequest, false, cancellationToken, isSubTaskPr));
            await Blocked(null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{prefix}: automatic merge failed: {exception.Message}");
        }
    }

    internal const string AutoMergeDisabledReason = "automatic merge is turned off (the auto-merge setting of the project is off)";

    /// <summary>The project's review setting; on when it is not wired or cannot be read.</summary>
    private bool IsReviewEnabled(string issueKey)
    {
        try
        {
            return isReviewEnabled?.Invoke(ProjectKeyOf(issueKey)) ?? true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{issueKey}: could not read the project's review setting; review is treated as enabled: {exception.Message}");
            return true;
        }
    }

    /// <summary>The project's sub-task review setting; off when it is not wired or cannot be read.</summary>
    private bool IsSubTaskReviewEnabled(string issueKey)
    {
        try
        {
            return isSubTaskReviewEnabled?.Invoke(ProjectKeyOf(issueKey)) ?? false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{issueKey}: could not read the project's sub-task review setting; sub-task review is treated as disabled: {exception.Message}");
            return false;
        }
    }

    /// <summary>The auto-merge setting of the project the issue belongs to; off when it cannot be read.</summary>
    private bool IsAutoMergeEnabled(string issueKey)
    {
        try
        {
            return isAutoMergeEnabled?.Invoke(ProjectKeyOf(issueKey)) ?? false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{issueKey}: could not read the project's auto-merge setting: {exception.Message}");
            return false;
        }
    }

    private async Task TrySetAutoMergeBlockedAsync(
        StoredAgentPullRequest pullRequest, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            pullRequests.SetAutoMergeBlocked(pullRequest.Id, reason);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pullRequest.PullRequest.JiraKey}: could not store the automatic-merge status: {exception.Message}");
            return;
        }

        // Comment only when the reason first appears or changes; the stored value is truncated, so compare that form too.
        if (reason is null)
        {
            return;
        }

        var storedReason = AgentPullRequestRepository.TruncateAutoMergeBlocked(reason) ?? reason;
        if (reason == pullRequest.AutoMergeBlocked || storedReason == pullRequest.AutoMergeBlocked)
        {
            return;
        }

        await PostAutoMergeBlockedCommentAsync(createTaskTracker, pullRequest.PullRequest, storedReason, cancellationToken);
    }

    /// <summary>
    /// Posts a Jira comment saying why a ready pull request is not merged automatically. A Jira failure is logged only.
    /// </summary>
    internal static async Task PostAutoMergeBlockedCommentAsync(
        Func<ITaskTracker>? createTaskTracker, AgentPullRequestRecord pullRequest, string reason,
        CancellationToken cancellationToken)
    {
        try
        {
            if (createTaskTracker is null)
            {
                return;
            }

            var text = $"Pull request #{pullRequest.PullRequestNumber} ({pullRequest.PullRequestUrl}) is ready to merge " +
                       $"but could not be merged automatically: {reason}. " +
                       "Use the Merge button on the dashboard to merge it manually.";
            var jira = createTaskTracker();
            try
            {
                await jira.AddCommentAsync(pullRequest.JiraKey, text, cancellationToken);
            }
            finally
            {
                (jira as IDisposable)?.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"{pullRequest.JiraKey}: could not comment on the blocked automatic merge: {exception.Message}");
        }
    }

    /// <summary>
    /// True when the reviewer's latest submitted review (pending reviews are ignored) is an APPROVED or COMMENTED
    /// review whose body contains the approval phrase. An earlier approval followed by a later non-approval review
    /// (changes requested, a comment without the phrase or a dismissed review) therefore no longer counts.
    /// </summary>
    private async Task<bool> IsLatestReviewerReviewApprovalAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var phrase = options.ApprovalPhrase;
        if (string.IsNullOrWhiteSpace(phrase))
        {
            return false;
        }

        var segments = new Uri(pullRequest.PullRequest.RepositoryUrl).AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 2)
        {
            return false;
        }

        var name = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        var path = $"repos/{segments[0]}/{name}/pulls/{pullRequest.PullRequest.PullRequestNumber}/reviews";

        using var http = gitHubHandler is null ? new HttpClient() : new HttpClient(gitHubHandler, disposeHandler: false);
        http.BaseAddress = gitHubApiUrl ?? new Uri("https://api.github.com/");
        http.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.RepositoryToken);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiAgent/1.0");

        static string? Normalize(string? login) =>
            login is not null && login.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase) ? login[..^5] : login;

        var reviewer = Normalize(options.ReviewerLogin);
        var reviews = new List<System.Text.Json.Nodes.JsonNode>();
        for (var page = 1; ; page++)
        {
            using var response = await http.GetAsync(
                $"{path}?per_page={ReviewGitHubClient.PageSize}&page={page}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"GitHub request GET {path} failed with {(int)response.StatusCode}.");
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var list = string.IsNullOrWhiteSpace(text)
                ? []
                : System.Text.Json.Nodes.JsonNode.Parse(text)?.AsArray() ?? [];
            reviews.AddRange(list.Where(item => item is not null)!);
            if (list.Count < ReviewGitHubClient.PageSize)
            {
                break;
            }
        }

        var latest = reviews
            .Where(review => string.Equals(
                Normalize(review["user"]?["login"]?.GetValue<string>()), reviewer, StringComparison.OrdinalIgnoreCase))
            .Where(review => !string.Equals(
                review["state"]?.GetValue<string>(), "PENDING", StringComparison.OrdinalIgnoreCase))
            .Select((review, order) => (review, order))
            .OrderBy(item => DateTimeOffset.TryParse(
                item.review["submitted_at"]?.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var submitted)
                ? submitted
                : DateTimeOffset.MinValue)
            .ThenBy(item => item.order)
            .Select(item => item.review)
            .LastOrDefault();
        if (latest is null)
        {
            return false;
        }

        var state = latest["state"]?.GetValue<string>();
        return (string.Equals(state, "APPROVED", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "COMMENTED", StringComparison.OrdinalIgnoreCase))
            && (latest["body"]?.GetValue<string>() ?? string.Empty).Contains(phrase, StringComparison.Ordinal);
    }

    internal static async Task SetReadinessLabelAsync(
        ITaskTracker jira, string issueKey, bool readyToMerge, CancellationToken cancellationToken)
    {
        var issue = await jira.GetIssueAsync(issueKey, cancellationToken);
        var hasLabel = issue.Labels.Contains(ReadyToMergeLabel, StringComparer.Ordinal);
        if (readyToMerge && !hasLabel)
        {
            await jira.AddLabelAsync(issueKey, ReadyToMergeLabel, cancellationToken);
        }
        else if (!readyToMerge && hasLabel)
        {
            await jira.RemoveLabelAsync(issueKey, ReadyToMergeLabel, cancellationToken);
        }
    }

    internal static async Task SetCloserLookLabelAsync(
        ITaskTracker jira, string issueKey, bool needsCloserLook, CancellationToken cancellationToken)
    {
        var issue = await jira.GetIssueAsync(issueKey, cancellationToken);
        var hasLabel = issue.Labels.Contains(NeedsCloserLookLabel, StringComparer.Ordinal);
        if (needsCloserLook && !hasLabel)
        {
            await jira.AddLabelAsync(issueKey, NeedsCloserLookLabel, cancellationToken);
        }
        else if (!needsCloserLook && hasLabel)
        {
            await jira.RemoveLabelAsync(issueKey, NeedsCloserLookLabel, cancellationToken);
        }
    }

    /// <summary>
    /// Applies the review-stuck flag for every task scanned this cycle, and clears it for tasks whose pull request was
    /// merged or closed (unless the task still has another open pull request). Tasks claimed elsewhere are left alone.
    /// </summary>
    private async Task<HashSet<string>> SyncReviewStuckLabelsAsync(
        IReadOnlyList<StoredAgentPullRequest> open, IReadOnlyList<StoredAgentPullRequest> closedNow,
        Dictionary<string, ReviewStuckScan> stuckScans, HashSet<long> scannedPullRequests,
        CancellationToken cancellationToken)
    {
        var synchronized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (createTaskTracker is null)
        {
            synchronized.UnionWith(closedNow.Select(pr => pr.PullRequest.JiraKey));
            return synchronized;
        }

        var openKeys = new HashSet<string>(open.Select(pr => pr.PullRequest.JiraKey), StringComparer.OrdinalIgnoreCase);
        var incompleteKeys = new HashSet<string>(
            open.Where(pr => !scannedPullRequests.Contains(pr.Id)).Select(pr => pr.PullRequest.JiraKey),
            StringComparer.OrdinalIgnoreCase);
        foreach (var closed in closedNow.Where(pr => !openKeys.Contains(pr.PullRequest.JiraKey)))
        {
            stuckScans.TryAdd(closed.PullRequest.JiraKey, ReviewStuckScan.Empty);
        }

        foreach (var (issueKey, scan) in stuckScans)
        {
            if (incompleteKeys.Contains(issueKey))
            {
                continue;
            }

            try
            {
                var jira = createTaskTracker();
                try
                {
                    await SyncReviewStuckLabelAsync(jira, issueKey, scan, openKeys.Contains, cancellationToken, stuckScans);
                }
                finally
                {
                    (jira as IDisposable)?.Dispose();
                }
                synchronized.Add(issueKey);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                    $"{issueKey}: could not update the review-stuck flag: {exception.Message}");
            }
        }

        return synchronized;
    }

    /// <summary>
    /// Sets the review-stuck flag on a task while one of its pull requests has review comments the agent gave up on
    /// (<see cref="ReviewCommentScan.FailedComments"/>: unresolved, and failed or out of attempts) or while one of its
    /// sub-tasks has the flag; clears it otherwise. The parent of a sub-task is flagged while any of its sub-tasks is.
    /// A parent with an open pull request of its own is only cleared by its own scan, which also counts its sub-tasks.
    /// When a flag is newly added, a comment says why, so the dashboard shows the task as waiting for the user.
    /// </summary>
    internal static async Task SyncReviewStuckLabelAsync(
        ITaskTracker tracker, string issueKey, ReviewStuckScan scan, Func<string, bool> hasOpenPullRequest,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, ReviewStuckScan>? scans = null)
    {
        await SyncReviewStuckLabelCoreAsync(
            tracker, issueKey, scan, hasOpenPullRequest, scans, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            cancellationToken);
    }

    private static async Task SyncReviewStuckLabelCoreAsync(
        ITaskTracker tracker, string issueKey, ReviewStuckScan scan, Func<string, bool> hasOpenPullRequest,
        IReadOnlyDictionary<string, ReviewStuckScan>? scans, HashSet<string> visited, CancellationToken cancellationToken)
    {
        if (!visited.Add(issueKey))
        {
            return;
        }

        var issue = await tracker.GetIssueAsync(issueKey, cancellationToken);
        var ownStuck = scan.IsStuck;
        var stuck = ownStuck || await HasStuckSubTaskAsync(tracker, issue, exceptKey: null, cancellationToken);
        await SetReviewStuckLabelAsync(tracker, issue, stuck, ownStuck
            ? OwnStuckReason(scan)
            : "Review stuck: a sub-task has review comments or a red build the Review agent could not fix; see the " +
              "sub-tasks flagged as review stuck. This flag is removed automatically once no sub-task is stuck.",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(issue.ParentKey))
        {
            return;
        }

        if (!stuck && hasOpenPullRequest(issue.ParentKey))
        {
            if (scans is not null && scans.TryGetValue(issue.ParentKey, out var parentScan))
            {
                await SyncReviewStuckLabelCoreAsync(
                    tracker, issue.ParentKey, parentScan, hasOpenPullRequest, scans, visited, cancellationToken);
            }
            return;
        }

        var parent = await tracker.GetIssueAsync(issue.ParentKey, cancellationToken);
        var parentStuck = stuck || await HasStuckSubTaskAsync(tracker, parent, exceptKey: issue.Key, cancellationToken);
        var stuckPullRequests = scan.StuckPullRequests.Concat(scan.CiStuck.Select(ci => ci.PullRequest))
            .DistinctBy(pr => pr.PullRequestNumber).ToList();
        await SetReviewStuckLabelAsync(tracker, parent, parentStuck,
            $"Review stuck: sub-task {issue.Key} has review comments or a red build the Review agent could not fix" +
            (stuckPullRequests.Count > 0
                ? $" ({string.Join(", ", stuckPullRequests.Select(Describe))})"
                : string.Empty) +
            ". This flag is removed automatically once no sub-task is stuck.",
            cancellationToken);
    }

    private static string Describe(AgentPullRequestRecord pr) =>
        string.IsNullOrWhiteSpace(pr.PullRequestUrl)
            ? $"PR #{pr.PullRequestNumber}"
            : $"PR #{pr.PullRequestNumber} ({pr.PullRequestUrl})";

    internal static string OwnStuckReason(ReviewStuckScan scan)
    {
        var parts = new List<string>();
        if (scan.FailedComments > 0)
        {
            parts.Add($"Review stuck: the Review agent gave up on {scan.FailedComments} review comment(s) on " +
                      $"{string.Join(", ", scan.StuckPullRequests.Select(Describe))}. A fix either kept failing " +
                      "(attempts used up) or needed changes outside the commented file. Fix the comment(s) " +
                      "by hand or resolve the review thread(s) on GitHub; this flag is removed automatically once no " +
                      "given-up comment is left unresolved. The reason per comment is in agent_review_attempts.last_error.");
        }

        foreach (var (pullRequest, diagnosis) in scan.CiStuck)
        {
            parts.Add($"Review stuck: the build of {Describe(pullRequest)} is still red after the Review agent's CI fix " +
                      $"attempts were used up. Diagnosis: {diagnosis}. Fix the build by hand; this flag is removed " +
                      "automatically once the checks are green.");
        }

        return string.Join(" ", parts);
    }

    private static async Task<bool> HasStuckSubTaskAsync(
        ITaskTracker tracker, TrackedIssue parent, string? exceptKey, CancellationToken cancellationToken)
    {
        var flagged = await tracker.SearchAsync(
            new TaskQuery([parent.ProjectKey]) { RequiredFlags = [ReviewStuckLabel] }, cancellationToken);
        return flagged.Any(task =>
            string.Equals(task.ParentKey, parent.Key, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(task.Key, exceptKey, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task SetReviewStuckLabelAsync(
        ITaskTracker tracker, TrackedIssue issue, bool stuck, string reason, CancellationToken cancellationToken)
    {
        var hasLabel = issue.Labels.Contains(ReviewStuckLabel, StringComparer.OrdinalIgnoreCase);
        if (stuck && !hasLabel)
        {
            await tracker.AddLabelAsync(issue.Key, ReviewStuckLabel, cancellationToken);
            await tracker.AddCommentAsync(issue.Key, reason, cancellationToken);
            AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{issue.Key}: {reason}");
        }
        else if (!stuck && hasLabel)
        {
            await tracker.RemoveLabelAsync(issue.Key, ReviewStuckLabel, cancellationToken);
            AgentLog.LogOutput(DFLogLevel.INFO, Category, $"{issue.Key}: review is no longer stuck; flag removed.");
        }
    }

    /// <summary>What the CI step did: whether it pushed a fix, and the diagnosis when the agent gave up.</summary>
    internal sealed record CiOutcome(bool Pushed, string? StuckDiagnosis)
    {
        public static CiOutcome Nothing { get; } = new(false, null);
    }

    /// <summary>
    /// Red-build reports per stored pull request id. A finished report for the same head commit is reused for a while,
    /// so a pull request that stays red does not download its logs and annotations again every cycle.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (DateTimeOffset At, CiFailureReport Report)> _ciReports = new();

    internal static readonly TimeSpan CiReportReuse = TimeSpan.FromMinutes(10);

    private async Task<CiFailureReport> GetCiReportAsync(
        ReviewGitHubClient client, StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var (_, headSha) = await client.GetHeadAsync(pullRequest, cancellationToken);
        if (_ciReports.TryGetValue(pullRequest.Id, out var cached)
            && string.Equals(cached.Report.HeadSha, headSha, StringComparison.OrdinalIgnoreCase)
            && DateTimeOffset.UtcNow - cached.At < CiReportReuse)
        {
            return cached.Report;
        }

        var report = await client.GetCiFailureReportAsync(pullRequest, cancellationToken);
        if (!report.Pending && report.Failed.Count > 0)
        {
            _ciReports[pullRequest.Id] = (DateTimeOffset.UtcNow, report);
        }
        else
        {
            _ciReports.TryRemove(pullRequest.Id, out _);
        }

        return report;
    }

    /// <summary>HTML marker of the agent's CI hand-over comment, one per head commit.</summary>
    internal static string CiCommentMarker(string headSha) => $"<!-- aiagent-ci-diagnosis:{headSha} -->";

    /// <summary>
    /// Looks at the checks of the pull request head once they have finished. Code failures are fixed (bounded
    /// attempts per pull request); infrastructure failures are re-run once; anything else, and a fix that is given
    /// up, gets one pull-request comment per head commit that says why the build is red.
    /// </summary>
    private async Task<CiOutcome> HandleCiAsync(
        AgentContext context, ReviewGitHubClient client, StoredAgentPullRequest pullRequest,
        CancellationToken cancellationToken)
    {
        var prefix = $"PR #{pullRequest.PullRequest.PullRequestNumber} ({pullRequest.PullRequest.JiraKey})";
        var report = await GetCiReportAsync(client, pullRequest, cancellationToken);
        long[] ciIds = [CiFailurePolicy.CiAttemptId];
        var used = attempts.GetAttempts(pullRequest.Id, ciIds).GetValueOrDefault(CiFailurePolicy.CiAttemptId);
        var action = CiFailurePolicy.Decide(report, used, options.CiFixMaxAttempts, options.FixCiFailures);
        switch (action)
        {
            case CiAction.None:
            case CiAction.Wait:
                return CiOutcome.Nothing;

            case CiAction.Rerun:
            {
                var rerun = false;
                foreach (var check in report.Failed)
                {
                    try
                    {
                        rerun |= await client.TryRerunFailedJobsAsync(pullRequest, check.Id, cancellationToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                            $"{prefix}: could not re-run CI check '{check.Name}': {exception.Message}");
                    }
                }

                if (rerun)
                {
                    _ciReports.TryRemove(pullRequest.Id, out _);
                    Log($"{prefix}: CI failed without a code error ({CiFailurePolicy.Diagnosis(report.Failed)}); re-ran the failed jobs once.");
                    return CiOutcome.Nothing;
                }

                await HandOverCiAsync(client, pullRequest, report,
                    CiFailurePolicy.HandOverReason(report, options.FixCiFailures, rerunRefused: true), cancellationToken);
                return CiOutcome.Nothing;
            }

            case CiAction.HandOver:
                await HandOverCiAsync(client, pullRequest, report,
                    CiFailurePolicy.HandOverReason(report, options.FixCiFailures), cancellationToken);
                return CiOutcome.Nothing;

            case CiAction.GiveUp:
            {
                var diagnosis = CiFailurePolicy.Diagnosis(report.Fixable);
                attempts.Record(context.AgentId, pullRequest.Id, ciIds, "Failed", countAttempt: false, $"CI still red: {diagnosis}");
                await HandOverCiAsync(client, pullRequest, report,
                    $"the agent tried {used} time(s) to fix it and gave up", cancellationToken);
                return new CiOutcome(false, diagnosis);
            }

            default:
            {
                _ciReports.TryRemove(pullRequest.Id, out _);
                FixResult? result = null;
                await (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance)
                    .Bind(context, Kind)(pullRequest.PullRequest.JiraKey, async run =>
                    {
                        result = await FixCiFailureAsync(context, client, pullRequest, report, run, cancellationToken);
                    });
                return new CiOutcome(result?.Outcome == FixOutcome.Pushed, null);
            }
        }
    }

    /// <summary>Posts the hand-over comment once per head commit; a GitHub failure is logged only.</summary>
    private async Task HandOverCiAsync(
        ReviewGitHubClient client, StoredAgentPullRequest pullRequest, CiFailureReport report, string reason,
        CancellationToken cancellationToken)
    {
        var prefix = $"PR #{pullRequest.PullRequest.PullRequestNumber} ({pullRequest.PullRequest.JiraKey})";
        var diagnosis = CiFailurePolicy.Diagnosis(report.Failed);
        Log($"{prefix}: CI is red and is not fixed automatically: {reason}. Diagnosis: {diagnosis}");
        try
        {
            var marker = CiCommentMarker(report.HeadSha);
            if (await client.HasPullRequestCommentAsync(pullRequest, marker, cancellationToken))
            {
                return;
            }

            await client.PostPullRequestCommentAsync(pullRequest, CiHandOverComment(report, reason), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"{prefix}: could not comment on the red build: {exception.Message}");
        }
    }

    internal static string CiHandOverComment(CiFailureReport report, string reason)
    {
        var text = new System.Text.StringBuilder();
        text.Append("**The CI build is red and the AI agent is not fixing it automatically**: ").Append(reason).Append(".\n\n");
        foreach (var check in report.Failed)
        {
            var line = CiFailurePolicy.Diagnosis([check]).Replace("<!--", "<!-", StringComparison.Ordinal);
            text.Append("- ").Append(line).Append('\n');
        }

        text.Append('\n').Append(CiCommentMarker(report.HeadSha));
        return text.ToString();
    }

    private async Task<FixResult> FixCiFailureAsync(
        AgentContext context, ReviewGitHubClient client, StoredAgentPullRequest pullRequest, CiFailureReport report, AiAgent.Metrics.IAgentRun run,
        CancellationToken cancellationToken)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        var allowed = CiFailurePolicy.AllowedFiles(report);
        var result = await InCheckoutAsync(context, client, pullRequest, report.HeadBranch, report.HeadSha, run,
            (flow, workspace) => flow.FixCiFailureAsync(
                pullRequest, report.HeadBranch, report.Fixable, allowed, options.CiFixMaxAttempts, workspace,
                cancellationToken),
            cancellationToken);
        if (result is not null)
        {
            Log($"PR #{number}: CI fix finished with {result.Outcome}" + (result.Error is null ? "." : $": {result.Error}"));
        }

        return result ?? new FixResult(FixOutcome.Skipped);
    }

    private void LogScan(StoredAgentPullRequest pullRequest, ReviewCommentScan scan)
    {
        var prefix = $"PR #{pullRequest.PullRequest.PullRequestNumber} ({pullRequest.PullRequest.JiraKey})";
        if (scan.OpenComments == 0)
        {
            Log($"{prefix} has no unresolved review comments.");
            return;
        }

        var reviewer = options.ReviewerLogin;
        var message = $"{prefix} has {scan.OpenComments} unresolved review comment(s); {scan.Actionable.Count} actionable " +
            $"from '{reviewer}'" +
            (scan.HandledComments > 0 ? $", {scan.HandledComments} from '{reviewer}' already handled" : string.Empty) +
            (scan.FailedComments > 0
                ? $", {scan.FailedComments} from '{reviewer}' marked failed (terminal failure or attempts exhausted; see agent_review_attempts)"
                : string.Empty) + ".";
        AgentLog.LogOutput(scan.FailedComments > 0 ? DFLogLevel.WARNING : DFLogLevel.INFO, Category, message);
        if (scan.OtherAuthors.Count > 0)
        {
            var authors = string.Join(", ", scan.OtherAuthors.Select(author => $"{author.Key} ({author.Value})"));
            Log($"{prefix}: ignoring comment(s) not from '{reviewer}'. Reviewers found: {authors}.");
        }
    }

    /// <summary>Returns the failed count, or null when the run did not complete (head moved or branch mismatch).</summary>
    private async Task<int?> FixPullRequestAsync(
        AgentContext context,
        ReviewGitHubClient client,
        StoredAgentPullRequest pullRequest,
        IReadOnlyList<ReviewComment> comments,
        IReadOnlyList<ReviewThreadMember> threadMembers,
        AiAgent.Metrics.IAgentRun run,
        CancellationToken cancellationToken)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        var (branch, headSha) = await client.GetHeadAsync(pullRequest, cancellationToken);
        if (comments.Any(comment => !string.Equals(comment.HeadSha, headSha, StringComparison.OrdinalIgnoreCase)))
        {
            Log($"PR #{number}: head moved while reading comments; retrying next cycle.");
            run.Discard();
            return null;
        }

        Log($"PR #{number}: fixing {comments.Count} comment(s) one at a time.");
        var result = await InCheckoutAsync(context, client, pullRequest, branch, headSha, run,
            (flow, workspace) => flow.RunAsync(pullRequest, branch, comments, workspace, cancellationToken, threadMembers),
            cancellationToken);
        if (result is null)
        {
            return null;
        }

        Log($"PR #{number}: fix run finished with {result.Outcome}; " +
            $"{result.PushedCount} pushed, {result.FailedCount} failed" +
            (result.Error is null ? "." : $". Last error: {result.Error}"));
        return result.FailedCount;
    }

    /// <summary>
    /// Clones the head branch into a fresh workspace, checks it is at <paramref name="headSha"/>, runs
    /// <paramref name="fix"/> with a fix flow whose validation runs in aiagent-runner, records the outcome on
    /// <paramref name="run"/> and removes the workspace (kept after a runner timeout or cancellation). Returns null
    /// when the branch has moved, so the caller retries in the next cycle.
    /// </summary>
    private async Task<FixResult?> InCheckoutAsync(
        AgentContext context,
        ReviewGitHubClient client,
        StoredAgentPullRequest pullRequest,
        string branch,
        string headSha,
        AiAgent.Metrics.IAgentRun run,
        Func<ReviewFixFlow, string, Task<FixResult>> fix,
        CancellationToken cancellationToken)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        var git = new ReviewGit(gitRunner);
        var workspaceRoot = options.WorkspaceRoot ?? RunnerPolicy.WorkspaceRoot;
        var workspace = Path.Combine(workspaceRoot, Guid.NewGuid().ToString("N"), "checkout");
        var quarantineWorkspace = false;
        try
        {
            await git.CloneAsync(new Uri(pullRequest.PullRequest.RepositoryUrl), branch, workspace, cancellationToken);
            var revision = await git.GetRevisionAsync(workspace, cancellationToken);
            if (!string.Equals(revision, headSha, StringComparison.OrdinalIgnoreCase))
            {
                Log($"PR #{number}: branch is at {revision}, expected {headSha}; retrying next cycle.");
                run.Discard();
                return null;
            }

            var runner = new RunnerFixRunner(runnerClient, context.Agent, options);
            // Project code (build/test) must never execute in the orchestrator container, which holds the mounted
            // configuration and private Git metadata. Validation runs inside aiagent-runner, which builds the projects
            // containing the changed files and runs the test projects that reference them; a non-zero runner exit
            // status fails the attempt.
            var flow = new ReviewFixFlow(
                context.AgentId, runner, git, NoLocalCommands.Instance, attempts, client,
                options.MaxAttempts, buildCommand: null, testCommand: null,
                rules: context.Rules.For(CapabilityRulesets.ReviewFixComments),
                isMasterTaskWithSubTasks: pr => plans is null || plans.HasSubTasks(pr.PullRequest.JiraKey));
            var result = await fix(flow, workspace);
            quarantineWorkspace = result.QuarantineWorkspace;
            MapOutcome(run, result);
            return result;
        }
        finally
        {
            if (quarantineWorkspace || cancellationToken.IsCancellationRequested)
            {
                Log($"PR #{number}: quarantining checkout '{workspace}' after runner timeout or cancellation.");
            }
            else
            {
                TryDelete(Path.GetDirectoryName(workspace)!);
                // GitRunner clones with --separate-git-dir into its private metadata root, outside the workspace;
                // remove that object database too so per-attempt clones do not accumulate on disk.
                TryDelete(Builder.BuilderCapability.GitMetadataDirectoryFor(workspace));
            }
        }
    }

    /// <summary>Succeeded only when a fix was pushed; a discarded fix or reached attempt limit is Failed.</summary>
    internal static void MapOutcome(AiAgent.Metrics.IAgentRun run, FixResult result)
    {
        switch (result.Outcome)
        {
            case FixOutcome.Pushed:
                run.Succeed();
                break;
            case FixOutcome.Skipped:
                // Every comment had used its attempts: nothing was attempted, so no run is recorded.
                run.Discard();
                break;
            case FixOutcome.NoChanges:
                run.Fail("The fix was discarded: the agent made no change.");
                break;
            default:
                run.Fail(result.Error ?? "The fix failed or the attempt limit was reached.");
                break;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"Could not delete directory '{path}': {exception.Message}");
        }
    }

    private static void Log(string message) => AgentLog.LogOutput(DFLogLevel.INFO, Category, message);

    /// <summary>Refuses local execution; validation belongs to aiagent-runner.</summary>
    private sealed class NoLocalCommands : IProjectCommandRunner
    {
        public static readonly NoLocalCommands Instance = new();

        public Task<string?> RunAsync(string command, string workspacePath, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("project commands are not executed in the orchestrator; validation runs in aiagent-runner.");
    }

    internal sealed class RunnerFixRunner(
        RunnerClient client, AgentDefinition agent, ReviewOptions options, string mode = RunnerModes.Review) : IFixRunner
    {
        public async Task RunAsync(string workspacePath, string prompt, CancellationToken cancellationToken)
        {
            var provider = new LanguageModelFactory().Create(agent).Provider;
            // Closing the request on timeout makes the runner cancel the job (it observes request abortion).
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.RunnerTimeout);
            RunnerResponse response;
            try
            {
                response = await client.RunAsync(
                    new RunnerRequest(
                        provider, agent.LlmModel ?? string.Empty, mode, workspacePath,
                        PromptComposer.Compose(agent, prompt),
                        provider == "copilot" ? options.CopilotToken : null),
                    timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"The runner did not finish within {options.RunnerTimeout.TotalMinutes:0} minute(s).");
            }

            if (response.ExitCode != 0)
            {
                throw new InvalidOperationException($"The runner exited with code {response.ExitCode}: {response.Output}");
            }
        }
    }
}
