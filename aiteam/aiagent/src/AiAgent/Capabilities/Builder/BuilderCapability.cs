using AiAgent.Core;
using AiAgent.Metrics;
using AiAgent.GitHub;
using AiAgent.LanguageModel;
using AiAgent.Repositories;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Builder;

/// <summary>
/// Implements planned tasks: plan gate, claim, branch, runner in 'implement' mode (build and test),
/// pull request through the GitHub core, flow step In Review, and failure recovery.
/// </summary>
internal sealed class BuilderCapability(
    Func<BuilderSettings> loadSettings,
    Func<IReadOnlyList<ManagerProject>> loadProjects,
    IAgentPlanRepository plans,
    Func<BuilderSettings, IBuilderTasks> jiraFactory,
    Func<Uri, BuilderSettings, GitHubCore> gitHubFactory,
    IRunnerClient runner,
    string workspaceRoot,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null,
    Func<string>? loadApprovalLabel = null,
    Func<string>? loadApprovedLabel = null) : IAgentCapability
{
    private const string Log = "Builder";

    /// <summary>The configured approval label (workflow_labels), so the planner recognizes the hold.</summary>
    private string ApprovalLabel => loadApprovalLabel?.Invoke() ?? AiAgent.Capabilities.Planning.PlanningConfiguration.DefaultApprovalLabel;

    /// <summary>The configured approved label (workflow_labels) a human adds to release a held issue.</summary>
    private string ApprovedLabel => loadApprovedLabel?.Invoke() ?? AiAgent.Capabilities.Planning.PlanningConfiguration.DefaultApprovedLabel;

    /// <summary>
    /// A held issue (approval label) is only eligible again once a human added the approved label; failed
    /// issues are never resumed. Comment text plays no part.
    /// </summary>
    private bool IsHeldForApproval(BuilderIssue issue, BuilderSettings settings) =>
        issue.Labels.Contains(ApprovalLabel) &&
        (issue.Labels.Contains(settings.FailureLabel) || !issue.Labels.Contains(ApprovedLabel));

    public AgentCapabilityKind Kind => AgentCapabilityKind.Builder;

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        var settings = loadSettings();
        var projects = loadProjects()
            .Where(project => context.ProjectKeys.Contains(project.JiraProjectKey, StringComparer.OrdinalIgnoreCase))
            .ToList();
        foreach (var project in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var jira = jiraFactory(settings);
            IReadOnlyList<BuilderIssue> candidates;
            try
            {
                candidates = await jira.FindWorkAsync(BuildQuery(settings, project.JiraProjectKey, ApprovalLabel), cancellationToken);
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested && exception is HttpRequestException or OperationCanceledException)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Task polling failed for {project.JiraProjectKey}: {exception.Message}. Retrying next cycle.");
                continue;
            }

            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsHeldForApproval(candidate, settings))
                {
                    continue;
                }

                try
                {
                    await ProcessAsync(context, settings, project, jira, candidate, cancellationToken);
                }
                catch (RunnerBusyException)
                {
                    AgentLog.LogOutput(DFLogLevel.INFO, Log, "The runner is busy; remaining issues wait for the next cycle.");
                    return;
                }
            }
        }
    }

    internal static TaskQuery BuildQuery(
        BuilderSettings settings, string projectKey, string approvalLabel = AiAgent.Capabilities.Planning.PlanningConfiguration.DefaultApprovalLabel) =>
        TaskQuery.ForProject(projectKey) with
        {
            Steps = [settings.SelectedStatus],
            ExcludeEpics = true,
            RequiredFlags = [settings.AnalyzedLabel],
            // The configured approval label is excluded at query level so a customized label still holds the issue
            // even when IsHeldForApproval is evaluated with the default label.
            ExcludedFlags = [settings.PickupLabel, approvalLabel],
            RequireJiraLabelsSynced = true,
            Order = TaskOrder.PriorityThenCreated
        };

    private async Task ProcessAsync(
        AgentContext context, BuilderSettings settings, ManagerProject project, IBuilderTasks jira,
        BuilderIssue candidate, CancellationToken cancellationToken)
    {
        // Claim before refreshing so eligibility is validated against state no other worker can change under us.
        using var claim = context.ClaimLock.TryAcquire(context.AgentId, candidate.Key);
        if (claim is null)
        {
            AgentLog.LogOutput(DFLogLevel.INFO, Log, $"Another worker is already processing {candidate.Key}.");
            return;
        }

        BuilderIssue issue;
        try
        {
            issue = await jira.GetIssueAsync(candidate.Key, cancellationToken);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested && exception is HttpRequestException or OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Could not refresh {candidate.Key} before claiming: {exception.Message}.");
            return;
        }

        if (issue.Labels.Contains(settings.PickupLabel) || issue.Labels.Contains(settings.FailureLabel) ||
            issue.Labels.Contains(settings.IgnoredLabel) ||
            IsHeldForApproval(issue, settings) ||
            !issue.Labels.Contains(settings.AnalyzedLabel) ||
            !string.Equals(issue.StatusName, candidate.StatusName, StringComparison.Ordinal))
        {
            return;
        }

        var repositoryUrl = new Uri(project.TargetRepositoryUrl);
        var fingerprint = ManagerPlan.Fingerprint(issue.Summary, issue.Description, repositoryUrl);
        var plan = plans.Get(context.AgentId, issue.Key);
        // Plan gate: a stored plan must be posted and its fingerprint must match the current requirements.
        var ownPlanInvalid = plan is not null && !(plan.PostedToJira && !string.IsNullOrWhiteSpace(plan.Plan) &&
            string.Equals(plan.RequirementsHash, fingerprint, StringComparison.Ordinal));
        if (plan is null || ownPlanInvalid)
        {
            // Fall back to a valid posted plan made by any agent.
            var shared = plans.FindPostedForIssue(issue.Key, fingerprint);
            if (shared is not null && !string.IsNullOrWhiteSpace(shared.Plan))
            {
                AgentLog.LogOutput(DFLogLevel.INFO, Log,
                    $"Using the plan for {issue.Key} made by agent {shared.AgentId}.");
                plan = shared;
                ownPlanInvalid = false;
            }
        }

        if (ownPlanInvalid)
        {
            await IgnoreAsync(context, jira, issue, "the stored plan is stale or not yet posted. Waiting for refreshed planning.", cancellationToken);
            return;
        }

        if (plan is null)
        {
            await IgnoreAsync(context, jira, issue, "no plan exists for it. Waiting for the Planning capability.", cancellationToken);
            return;
        }

        var openBlockers = JiraWorkflowRules.OpenBlockers(issue.Blockers, settings.DoneStatus);
        if (openBlockers.Count > 0)
        {
            await IgnoreAsync(context, jira, issue,
                $"it is blocked by tasks that are not {settings.DoneStatus} yet: {JiraWorkflowRules.DescribeBlockers(openBlockers)}.",
                cancellationToken);
            return;
        }

        await IgnoredTaskNotifier.ClearAsync(
            issue.Key, issue.Labels, jira.RemoveLabelAsync,
            message => AgentLog.LogOutput(DFLogLevel.WARNING, Log, message), cancellationToken);
        AgentLog.LogOutput(DFLogLevel.INFO, Log, $"Claiming {issue.Key}: {issue.Summary}");
        // Planning runs first and consumes both approval labels once approved and strips the NeedsApproval marker,
        // so neither is a reliable signal. MarkPlanAwaitingApproval also writes a Builder-owned resume marker behind
        // the triage marker; it survives the planner's strip and is consumed here.
        var resumed = (issue.Labels.Contains(ApprovalLabel) && issue.Labels.Contains(ApprovedLabel)) ||
            AiAgent.Capabilities.Planning.TriageResult.ReadMarker(plan.Plan) == AiAgent.Capabilities.Planning.TriageDecision.NeedsApproval ||
            plan.Plan.StartsWith(ResumeMarker, StringComparison.Ordinal);
        var record = (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance).Bind(context, Kind);
        await record(issue.Key, run =>
            ImplementAsync(context, settings, repositoryUrl, jira, issue, plan, run, resumed, cancellationToken));
    }

    private const string ResumeMarker = "[builder:approval-resume]";

    private static string StripResumeMarker(string plan) =>
        plan.StartsWith(ResumeMarker, StringComparison.Ordinal) ? plan[ResumeMarker.Length..].TrimStart('\r', '\n') : plan;

    private void MarkPlanAwaitingApproval(AgentContext context, string issueKey, AgentPlan storedPlan)
    {
        var marker = AiAgent.Capabilities.Planning.TriageResult.MarkerFor(AiAgent.Capabilities.Planning.TriageDecision.NeedsApproval);
        // Failures propagate so the run is treated as failed instead of releasing an ungated issue.
        // The plan may belong to another agent (FindPostedForIssue), so update the row that actually stores it.
        if (AiAgent.Capabilities.Planning.TriageResult.ReadMarker(storedPlan.Plan) != AiAgent.Capabilities.Planning.TriageDecision.NeedsApproval)
        {
            plans.ReplacePlan(storedPlan.AgentId, issueKey, storedPlan.RequirementsHash!, $"{marker}\n{ResumeMarker}\n{StripResumeMarker(storedPlan.Plan)}");
        }
        plans.MarkHumanGated(storedPlan.AgentId, issueKey, "approval");
    }

    private static Task IgnoreAsync(
        AgentContext context, IBuilderTasks jira, BuilderIssue issue, string reason, CancellationToken cancellationToken)
    {
        AgentLog.LogOutput(DFLogLevel.WARNING, Log, $"Skipping {issue.Key}: {reason}");
        return IgnoredTaskNotifier.NotifyAsync(
            context.Agent.Name, issue.Key, reason, jira.GetCommentsAsync, jira.AddCommentAsync, jira.AddLabelAsync,
            message => AgentLog.LogOutput(DFLogLevel.WARNING, Log, message), cancellationToken);
    }

    private async Task ImplementAsync(
        AgentContext context, BuilderSettings settings, Uri repositoryUrl, IBuilderTasks jira, BuilderIssue issue,
        AgentPlan storedPlan, AiAgent.Metrics.IAgentRun run, bool resumed, CancellationToken cancellationToken)
    {
        string? workspacePath = null;
        string? branchName = null;
        string? pushedBranch = null;
        string? pullRequestUrl = null;
        var inProgressAttempted = false;
        var inProgressCompleted = false;
        var resultCommentPosted = false;
        var pushStarted = false;
        var delivered = false;
        try
        {
            if (resumed)
            {
                // Mirrors the planner: the approval is consumed when the resumed run starts.
                await jira.RemoveLabelAsync(issue.Key, ApprovalLabel, cancellationToken);
                await jira.RemoveLabelAsync(issue.Key, ApprovedLabel, cancellationToken);
            }

            await jira.AddLabelAsync(issue.Key, settings.PickupLabel, cancellationToken);
            inProgressAttempted = true;
            inProgressCompleted = await TryAsync(issue.Key, $"move to \"{settings.InProgressStatus}\"",
                () => jira.TransitionToAsync(issue.Key, settings.InProgressStatus, cancellationToken),
                jira, cancellationToken);

            var gitHub = gitHubFactory(repositoryUrl, settings);
            var baseBranch = issue.ParentKey is null ? null : JiraWorkflowRules.ParentBranchName(issue.ParentKey);
            workspacePath = Path.Combine(workspaceRoot, "aiagent-" + Guid.NewGuid().ToString("N"));
            branchName = await gitHub.CloneAndBranchAsync(
                workspacePath, issue.Key, issue.Summary, baseBranch, cancellationToken);

            var plan = StripResumeMarker(AiAgent.Capabilities.Planning.TriageResult.StripMarker(storedPlan.Plan));

            var before = await jira.GetIssueAsync(issue.Key, cancellationToken);
            if (ManagerPlan.Fingerprint(before.Summary, before.Description, repositoryUrl) !=
                ManagerPlan.Fingerprint(issue.Summary, issue.Description, repositoryUrl))
            {
                throw new InvalidOperationException(RequirementsChangedMessage);
            }

            var result = await RunRunnerAsync(context, settings, RunnerModes.Implement, workspacePath,
                PromptBuilder.BuildImplementationPrompt(
                    issue, plan, baseBranch, context.Rules.For(CapabilityRulesets.BuilderImplement), resumed),
                cancellationToken);
            var output = BuilderOutput.Parse(result);
            if (output.Outcome == BuilderOutcome.Failed)
            {
                throw new InvalidOperationException(BuilderOutput.MissingQuestionMessage);
            }

            if (output.Outcome == BuilderOutcome.NeedsApproval)
            {
                // Nothing was committed or pushed (the branch only exists locally), so discarding the workspace
                // removes the partial work and a resumed run starts clean.
                await jira.AddCommentAsync(issue.Key, output.Question!, cancellationToken);
                await jira.AddLabelAsync(issue.Key, ApprovalLabel, cancellationToken);
                // Planning runs before the Builder and clears approval labels on a posted plan that is not gated.
                // Mark the plan as awaiting approval so Planning leaves the issue gated until a human approves.
                MarkPlanAwaitingApproval(context, issue.Key, storedPlan);
                await ReleaseAsync(settings, jira, issue, inProgressCompleted, cancellationToken);
                DeleteWorkspace(workspacePath);
                workspacePath = null;
                delivered = true;
                run.Succeed();
                AgentLog.LogOutput(DFLogLevel.INFO, Log, $"{issue.Key} is awaiting approval.");
                return;
            }

            pushStarted = true;
            var push = await gitHub.CommitAndPushAsync(
                workspacePath, branchName, issue.Key, issue.Summary, cancellationToken);
            var message = push.Message;
            if (push.Pushed)
            {
                pushedBranch = branchName;
                var pullRequest = await gitHub.OpenPullRequestAsync(
                    context.AgentId, issue.Key, issue.Summary, branchName, baseBranch,
                    $"Implements {issue.Key}: {issue.Summary}\n\nGenerated by aiAgent.", cancellationToken);
                pullRequestUrl = pullRequest.PullRequestUrl;
                message += $" Pull request: {pullRequestUrl}";
            }
            else if (inProgressCompleted && issue.StatusName.Length > 0 &&
                !string.Equals(issue.StatusName, settings.InProgressStatus, StringComparison.OrdinalIgnoreCase))
            {
                await jira.TransitionToAsync(issue.Key, issue.StatusName, cancellationToken);
                message += " No pull request was created and the issue status was left unchanged.";
            }

            await jira.AddCommentAsync(
                issue.Key, PromptBuilder.BuildResultComment(result, message, storedPlan), cancellationToken);
            resultCommentPosted = true;
            if (pullRequestUrl is not null)
            {
                await jira.TransitionToAsync(issue.Key, settings.InReviewStatus, cancellationToken);
            }

            delivered = true;
            // The runner only returns success when the build and tests passed.
            if (pullRequestUrl is not null)
            {
                run.Succeed();
            }
            else
            {
                run.Fail(string.IsNullOrWhiteSpace(message) ? "Nothing to commit." : message);
            }

            AgentLog.LogOutput(DFLogLevel.INFO, Log, $"Completed {issue.Key}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (await RecoverFromShutdownAsync(settings, jira, issue, pushStarted, pushedBranch, branchName,
                    workspacePath, pullRequestUrl, inProgressAttempted, resultCommentPosted))
            {
                DeleteWorkspace(workspacePath);
                workspacePath = null;
            }

            throw;
        }
        catch (RunnerBusyException)
        {
            await ReleaseAsync(settings, jira, issue, inProgressCompleted, cancellationToken);
            DeleteWorkspace(workspacePath);
            workspacePath = null;
            throw;
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Processing {issue.Key} failed: {exception.Message}");
            run.Fail(exception.Message);
            await ReportFailureAsync(settings, jira, issue, exception, pushedBranch, branchName, workspacePath,
                pullRequestUrl, inProgressAttempted, resultCommentPosted, cancellationToken);
        }
        finally
        {
            if (delivered)
            {
                DeleteWorkspace(workspacePath);
            }
            else if (workspacePath is not null)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Log,
                    $"Retained temporary workspace for {issue.Key} at {workspacePath}." +
                    (pushedBranch is not null ? $" Pushed branch: {pushedBranch}." : branchName is not null ? $" Local branch: {branchName}." : ""));
            }
        }
    }

    internal static readonly TimeSpan ShutdownRecoveryTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Bounded recovery when shutdown interrupts work after pickup. Uses its own token so the pickup is not left
    /// orphaned: unpushed work is released for a clean retry; possibly pushed work keeps the pickup label (duplicate-work
    /// protection) and gets a failure report with recovery instructions. Returns true when the issue was released.
    /// </summary>
    private static async Task<bool> RecoverFromShutdownAsync(
        BuilderSettings settings, IBuilderTasks jira, BuilderIssue issue, bool pushStarted, string? pushedBranch,
        string? branchName, string? workspacePath, string? pullRequestUrl, bool inProgressAttempted,
        bool resultCommentPosted)
    {
        using var recovery = new CancellationTokenSource(ShutdownRecoveryTimeout);
        try
        {
            if (!pushStarted && pushedBranch is null)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Log, $"Shutdown interrupted {issue.Key} before pushing; releasing the issue.");
                await ReleaseAsync(settings, jira, issue, inProgressAttempted, recovery.Token);
                return true;
            }

            var interruptedBranch = pushedBranch ?? branchName;
            AgentLog.LogOutput(DFLogLevel.WARNING, Log,
                $"Shutdown interrupted {issue.Key} after a push may have completed (branch: {interruptedBranch ?? "none"}); reporting for manual recovery.");
            await ReportFailureAsync(settings, jira, issue,
                new OperationCanceledException(
                    "The agent shut down while delivering the implementation; the branch may already have been pushed."),
                interruptedBranch, branchName, workspacePath, pullRequestUrl, inProgressAttempted,
                resultCommentPosted, recovery.Token);
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log,
                $"Shutdown recovery for {issue.Key} failed: {exception.Message}. The `{settings.PickupLabel}` label may remain; " +
                $"pushed branch: {pushedBranch ?? "unknown"}; local branch: {branchName ?? "none"}; workspace: {workspacePath ?? "none"}.");
        }

        return false;
    }

    internal const string RequirementsChangedMessage =
        "The task requirements changed after pickup. Refresh the plan before retrying implementation.";

    private async Task<string> RunRunnerAsync(
        AgentContext context, BuilderSettings settings, string mode, string workspace, string prompt,
        CancellationToken cancellationToken)
    {
        var agent = context.Agent;
        // Resolve provider and model through the factory so provider defaults and model normalization apply.
        var model = new LanguageModelFactory().Create(agent);
        var isCopilot = model.Provider == "copilot";
        var response = await runner.RunAsync(
            new RunnerRequest(
                model.Provider,
                model.Model,
                mode,
                workspace,
                PromptComposer.Compose(agent, prompt),
                isCopilot ? settings.AgentGitHubToken : null),
            cancellationToken);
        return response.ExitCode == 0
            ? response.Output
            : throw new InvalidOperationException(
                $"The runner failed in '{mode}' mode with exit code {response.ExitCode}: {PromptBuilder.LimitForComment(response.Output)}");
    }

    /// <summary>Runs a non-critical task step; failures are logged and commented, never thrown.</summary>
    private static async Task<bool> TryAsync(
        string key, string action, Func<Task> step, IBuilderTasks jira, CancellationToken cancellationToken)
    {
        try
        {
            await step();
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Could not {action} {key}: {exception.Message}");
            try
            {
                await jira.AddCommentAsync(
                    key,
                    $"aiAgent could not {action}: {PromptBuilder.LimitForComment(exception.Message)}\n\nWork continues.",
                    cancellationToken);
            }
            catch (Exception notificationException) when (!cancellationToken.IsCancellationRequested)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Could not post the warning for {key}: {notificationException.Message}");
            }

            return false;
        }
    }

    /// <summary>Undoes the pickup (label and status) when the runner had no free slot.</summary>
    private static async Task ReleaseAsync(
        BuilderSettings settings, IBuilderTasks jira, BuilderIssue issue, bool inProgressCompleted,
        CancellationToken cancellationToken)
    {
        var labelRemoved = false;
        try
        {
            await jira.RemoveLabelAsync(issue.Key, settings.PickupLabel, cancellationToken);
            labelRemoved = true;
            if (inProgressCompleted && issue.StatusName.Length > 0 &&
                !string.Equals(issue.StatusName, settings.InProgressStatus, StringComparison.OrdinalIgnoreCase))
            {
                await jira.TransitionToAsync(issue.Key, issue.StatusName, cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log, $"Could not release {issue.Key}: {exception.Message}");
            if (!labelRemoved)
            {
                return;
            }

            // The pickup label is gone but the status was not restored, so the issue would no longer match the
            // pickup query and would be silently stranded. Mark it failed and explain how to recover.
            try
            {
                await jira.AddLabelAsync(issue.Key, settings.FailureLabel, cancellationToken);
                await jira.AddCommentAsync(
                    issue.Key,
                    $"aiAgent could not finish releasing this issue: {PromptBuilder.LimitForComment(exception.Message)}\n\n" +
                    $"The `{settings.PickupLabel}` label was removed, but the issue may still be in \"{settings.InProgressStatus}\". " +
                    $"Move it back to \"{issue.StatusName}\" and remove the `{settings.FailureLabel}` label to allow it to be picked up again.",
                    cancellationToken);
            }
            catch (Exception notificationException) when (!cancellationToken.IsCancellationRequested)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, Log,
                    $"Could not report the incomplete release of {issue.Key} on the task: {notificationException.Message}. " +
                    $"Move it back to {issue.StatusName} manually.");
            }
        }
    }

    private static void DeleteWorkspace(string? workspacePath)
    {
        if (workspacePath is null)
        {
            return;
        }

        DeleteDirectory(workspacePath, "temporary workspace");
        // GitRunner keeps the trusted Git metadata outside the workspace; remove it together with the
        // workspace so per-job object databases do not accumulate. Retained workspaces keep theirs.
        DeleteDirectory(GitMetadataDirectoryFor(workspacePath), "Git metadata for workspace " + workspacePath);
    }

    private static void DeleteDirectory(string path, string description)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Log, $"Could not remove {description} at {path}: {exception.Message}");
        }
    }

    /// <summary>
    /// Mirrors the default metadata location used by <see cref="GitRunner"/> (the GitRunner the builder is
    /// wired with in Program.cs uses the default metadata root). Keep in sync with GitRunner.MetadataDirectoryFor.
    /// </summary>
    internal static string GitMetadataDirectoryFor(string checkoutPath)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkoutPath));
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)))[..32]
            .ToLowerInvariant();
        return Path.Combine(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "aiagent-git-metadata")), hash);
    }

    private static async Task ReportFailureAsync(
        BuilderSettings settings, IBuilderTasks jira, BuilderIssue issue, Exception exception,
        string? pushedBranch, string? branchName, string? workspacePath, string? pullRequestUrl,
        bool inProgressAttempted, bool resultCommentPosted, CancellationToken cancellationToken)
    {
        var statusRestored = false;
        var requirementsChanged = exception is InvalidOperationException &&
            exception.Message.StartsWith("The task requirements changed after pickup.", StringComparison.Ordinal);
        var needsRestore = inProgressAttempted && issue.StatusName.Length > 0 &&
            !string.Equals(issue.StatusName, settings.InProgressStatus, StringComparison.OrdinalIgnoreCase);
        if (pushedBranch is null && needsRestore)
        {
            try
            {
                await jira.TransitionToAsync(issue.Key, issue.StatusName, cancellationToken);
                statusRestored = true;
            }
            catch (Exception restoreException) when (!cancellationToken.IsCancellationRequested)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, Log,
                    $"Could not restore the status of {issue.Key} to {issue.StatusName}: {restoreException.Message}");
            }
        }

        try
        {
            await jira.AddLabelAsync(issue.Key, settings.FailureLabel, cancellationToken);
            string recovery;
            if (pushedBranch is not null)
            {
                recovery = pullRequestUrl is null
                    ? $"The changes were already pushed to `{pushedBranch}`. Create or locate a pull request for this branch, post its URL as a task comment, and move the issue to \"{settings.InReviewStatus}\". Do not rerun the implementation."
                    : resultCommentPosted
                        ? $"The pull request is {pullRequestUrl} and its result is posted on the task. Retry moving the issue to \"{settings.InReviewStatus}\" without rerunning the implementation."
                        : $"The pull request is {pullRequestUrl}. Post its URL and the implementation result as a task comment, then move the issue to \"{settings.InReviewStatus}\". Do not rerun the implementation.";
            }
            else
            {
                var where = branchName is not null
                    ? $"The local branch `{branchName}` is retained in the agent workspace."
                    : workspacePath is not null ? "The agent workspace is retained for recovery." : "No workspace was created.";
                var status = statusRestored
                    ? $"The issue status was restored to \"{issue.StatusName}\"."
                    : inProgressAttempted && issue.StatusName.Length == 0
                        ? "The issue's original status could not be determined; verify its status before retrying."
                        : needsRestore
                            ? $"The issue may still be in \"{settings.InProgressStatus}\"; move it back to \"{issue.StatusName}\" before retrying."
                            : "The issue status was not changed by the agent.";
                recovery = $"{where} {status}";
            }

            var labelAdvice = pushedBranch is not null
                ? $"The `{settings.PickupLabel}` label remains in place to prevent automatic duplicate work. Do not remove it to rerun implementation."
                : requirementsChanged
                    ? $"The `{settings.PickupLabel}` and `{settings.FailureLabel}` labels remain in place. Remove both to allow the plan to be refreshed and the issue retried."
                    : $"The `{settings.PickupLabel}` label remains in place. Remove it (and `{settings.FailureLabel}`) after resolving the failure to allow the issue to be picked up again.";
            await jira.AddCommentAsync(
                issue.Key,
                $"aiAgent could not complete this task: {PromptBuilder.LimitForComment(exception.Message)}\n\n{labelAdvice}\n\n{recovery}",
                cancellationToken);
        }
        catch (Exception notificationException) when (!cancellationToken.IsCancellationRequested)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Log,
                $"Could not report the failure for {issue.Key} on the task: {notificationException.Message}. " +
                $"Pushed branch: {pushedBranch ?? "none"}; local branch: {branchName ?? "none"}.");
        }
    }
}
