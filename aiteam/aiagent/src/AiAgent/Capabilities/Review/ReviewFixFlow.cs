using AiAgent.Core;
using System.Text;
using AiAgent.Repositories;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Review;

/// <summary>Decisions of the fix flow that do not need I/O.</summary>
public static class FixDecision
{
    /// <summary>Status after an attempt that did not push: Pending to retry, Failed once attempts are used up.</summary>
    public static string StatusAfterUnsuccessfulAttempt(int attemptsUsed, int maxAttempts) =>
        attemptsUsed >= maxAttempts ? "Failed" : "Pending";

    /// <summary>Changed files outside the cited set.</summary>
    public static IReadOnlyList<string> OutOfBounds(IEnumerable<string> changed, IEnumerable<string> cited)
    {
        var allowed = new HashSet<string>(cited, StringComparer.Ordinal);
        return changed.Where(path =>
            path.StartsWith("UserSettings/", StringComparison.Ordinal) || !allowed.Contains(path)).ToList();
    }
}

/// <summary>
/// Fixes a pull request's review comments one at a time. For each comment: prompt with only that comment, the
/// runner, bounds check (only the comment's file), build/test, then a separate commit and push whose message
/// says what was fixed and where. A comment with nothing to fix gets a reply in its thread. Pushes only to the PR head branch, never forced, and never when nothing changed.
/// After the run, review threads whose comments were all handled are resolved on GitHub. A comment with
/// nothing to fix counts as handled, except for a master task that has sub-tasks: its thread stays open for a human.
/// </summary>
public sealed class ReviewFixFlow(
    long agentId,
    IFixRunner runner,
    ReviewGit git,
    IProjectCommandRunner commands,
    IReviewAttemptStore attempts,
    IReviewThreadResolver resolver,
    int maxAttempts,
    string? buildCommand,
    string? testCommand,
    IReadOnlyList<string>? rules = null,
    Func<StoredAgentPullRequest, bool>? isMasterTaskWithSubTasks = null)
{
    private const string Category = "ReviewFix";

    /// <summary>Reply posted in the review thread when the AI agent finds nothing to change.</summary>
    public const string NoFixReplyText =
        "The AI agent reviewed this comment but did not find any fix to make, so no changes were pushed.";

    /// <summary>Wording used before no-change threads were resolved; still recognised as the agent's own reply.</summary>
    private const string LegacyNoFixReplyText = NoFixReplyText + " Leaving this thread open for a human reviewer.";

    public async Task<FixResult> RunAsync(
        StoredAgentPullRequest pullRequest,
        string headBranch,
        IReadOnlyList<ReviewComment> comments,
        string workspacePath,
        CancellationToken cancellationToken,
        IReadOnlyList<ReviewThreadMember>? threadMembers = null)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        if (!ReviewGit.IsPushableBranch(headBranch))
        {
            var error = $"Refusing to push to branch '{headBranch}'.";
            AgentLog.LogOutput(DFLogLevel.ERROR, Category, $"PR #{number}: {error}");
            attempts.Record(agentId, pullRequest.Id, comments.Select(c => c.Id).ToList(), "Failed",
                countAttempt: false, error);
            return new FixResult(FixOutcome.Failed, error, FailedCount: comments.Count);
        }

        // The agent's own no-fix replies can come back as actionable comments when the reviewer login is the
        // account that posts them. Persist them as handled so later scans skip them and they are never answered.
        var generatedReplies = comments.Where(IsGeneratedReply).Select(c => c.Id).ToList();
        if (generatedReplies.Count > 0)
        {
            attempts.Record(agentId, pullRequest.Id, generatedReplies, "Resolved", countAttempt: false, error: null);
        }

        var used = attempts.GetAttempts(pullRequest.Id, comments.Select(c => c.Id).ToList());
        var eligible = comments
            .Where(c => !IsGeneratedReply(c) && used.GetValueOrDefault(c.Id) < maxAttempts)
            .ToList();
        if (eligible.Count == 0)
        {
            return new FixResult(FixOutcome.Skipped);
        }

        var pushed = 0;
        var failed = 0;
        var quarantineWorkspace = false;
        string? lastError = null;
        var pushedIds = new HashSet<long>();
        var noChangeIds = new HashSet<long>();
        try
        {
            for (var index = 0; index < eligible.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var comment = eligible[index];
                AgentLog.LogOutput(DFLogLevel.INFO, Category,
                    $"PR #{number}: fixing comment {comment.Id} ({index + 1} of {eligible.Count}) " +
                    $"at {comment.Path}:{comment.Line?.ToString() ?? "-"}.");
                var result = await FixCommentAsync(
                    pullRequest, headBranch, comment, used.GetValueOrDefault(comment.Id), workspacePath, cancellationToken);
                switch (result.Outcome)
                {
                    case FixOutcome.Pushed:
                        pushed++;
                        pushedIds.Add(comment.Id);
                        break;
                    case FixOutcome.NoChanges:
                        noChangeIds.Add(comment.Id);
                        break;
                    case FixOutcome.Failed:
                        failed++;
                        lastError = result.Error;
                        break;
                }
                quarantineWorkspace |= result.QuarantineWorkspace;

                if (result.StopRemaining)
                {
                    AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                        $"PR #{number}: stopping; {eligible.Count - index - 1} comment(s) left for the next cycle.");
                    break;
                }
            }
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                await ResolveCompletedThreadsAsync(
                    pullRequest, comments, pushedIds, noChangeIds, used, threadMembers, cancellationToken);
            }
        }

        var outcome = pushed > 0 ? FixOutcome.Pushed : failed > 0 ? FixOutcome.Failed : FixOutcome.NoChanges;
        return new FixResult(outcome, lastError, pushed, failed, quarantineWorkspace);
    }

    /// <summary>True when the comment is a no-fix reply this flow posted itself.</summary>
    public static bool IsGeneratedReply(ReviewComment comment) =>
        comment.Body?.Trim() is NoFixReplyText or LegacyNoFixReplyText;

    private async Task<CommentResult> FixCommentAsync(
        StoredAgentPullRequest pullRequest,
        string headBranch,
        ReviewComment comment,
        int attemptsUsed,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        long[] ids = [comment.Id];
        var prompt = ReviewPromptBuilder.Build([comment], rules);
        if (Encoding.UTF8.GetByteCount(prompt) > ReviewPromptBuilder.MaxPromptLengthBytes)
        {
            return Fail(pullRequest, ids, attemptsUsed, "The review comment exceeds the maximum prompt size.", terminal: true);
        }

        return await ApplyFixAsync(
            pullRequest, headBranch, ids, attemptsUsed, maxAttempts, prompt,
            ReviewPromptBuilder.CitedPaths([comment]), "the cited file",
            ReviewCommitMessage.Build(pullRequest.PullRequest.JiraKey, comment), $"comment {comment.Id}", "Resolved",
            reason => NoChangesAsync(pullRequest, comment, reason, cancellationToken),
            workspacePath, cancellationToken);
    }

    /// <summary>
    /// Fixes a red build: one runner call with the failed checks, bounded to <paramref name="allowedFiles"/>, then one
    /// commit and push to the head branch. Attempts are counted on <see cref="CiFailurePolicy.CiAttemptId"/> and limited
    /// to <paramref name="ciMaxAttempts"/> per pull request. A pushed fix stays Pending: the next cycle sees whether the
    /// build went green. A run that changes nothing is a failed attempt (the build is still red).
    /// </summary>
    public async Task<FixResult> FixCiFailureAsync(
        StoredAgentPullRequest pullRequest,
        string headBranch,
        IReadOnlyList<CiFailedCheck> checks,
        IReadOnlyList<string> allowedFiles,
        int ciMaxAttempts,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        long[] ids = [CiFailurePolicy.CiAttemptId];
        var number = pullRequest.PullRequest.PullRequestNumber;
        if (!ReviewGit.IsPushableBranch(headBranch))
        {
            var error = $"Refusing to push to branch '{headBranch}'.";
            AgentLog.LogOutput(DFLogLevel.ERROR, Category, $"PR #{number}: {error}");
            attempts.Record(agentId, pullRequest.Id, ids, "Failed", countAttempt: false, error);
            return new FixResult(FixOutcome.Failed, error, FailedCount: 1);
        }

        var used = attempts.GetAttempts(pullRequest.Id, ids).GetValueOrDefault(CiFailurePolicy.CiAttemptId);
        if (used >= ciMaxAttempts)
        {
            return new FixResult(FixOutcome.Skipped);
        }

        var prompt = CiFixPromptBuilder.Build(checks, allowedFiles, rules);
        CommentResult result;
        if (Encoding.UTF8.GetByteCount(prompt) > ReviewPromptBuilder.MaxPromptLengthBytes)
        {
            result = Fail(pullRequest, ids, used, "The CI failure exceeds the maximum prompt size.", terminal: true);
        }
        else
        {
            AgentLog.LogOutput(DFLogLevel.INFO, Category,
                $"PR #{number}: fixing the CI failure (attempt {used + 1} of {ciMaxAttempts}): {CiFailurePolicy.Diagnosis(checks)}");
            result = await ApplyFixAsync(
                pullRequest, headBranch, ids, used, ciMaxAttempts, prompt, allowedFiles, "the allowed files",
                CiFixPromptBuilder.CommitMessage(pullRequest.PullRequest.JiraKey, checks), "the CI failure", "Pending",
                reason => Task.FromResult(Fail(
                    pullRequest, ids, used, $"The CI fix was discarded: {reason}.", limit: ciMaxAttempts)),
                workspacePath, cancellationToken);
        }

        return result.Outcome == FixOutcome.Pushed
            ? new FixResult(FixOutcome.Pushed, PushedCount: 1)
            : new FixResult(FixOutcome.Failed, result.Error, FailedCount: 1, QuarantineWorkspace: result.QuarantineWorkspace);
    }

    /// <summary>
    /// The guarded part of every fix: runner, bounds check against <paramref name="allowedPaths"/>, build/test,
    /// a second bounds check, one commit and a push to the head branch that is never forced. Attempts are counted
    /// once the runner has accepted the job, so a busy runner never uses one up.
    /// </summary>
    private async Task<CommentResult> ApplyFixAsync(
        StoredAgentPullRequest pullRequest,
        string headBranch,
        long[] ids,
        int attemptsUsed,
        int limit,
        string prompt,
        IReadOnlyList<string> allowedPaths,
        string scope,
        string commitMessage,
        string subject,
        string pushedStatus,
        Func<string, Task<CommentResult>> onNoChanges,
        string workspacePath,
        CancellationToken cancellationToken)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        var baselineRevision = await git.GetRevisionAsync(workspacePath, cancellationToken);
        // Mark the item in progress; the attempt is counted only once the runner has accepted the job,
        // so capacity rejections (RunnerBusyException) never use up its attempt limit.
        attempts.Record(agentId, pullRequest.Id, ids, "InProgress", countAttempt: false, error: null);
        var committed = false;
        try
        {
            try
            {
                await runner.RunAsync(workspacePath, prompt, cancellationToken);
            }
            catch (TimeoutException exception)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Runner cancelled by agent shutdown.", exception, cancellationToken);
                }

                attempts.Record(agentId, pullRequest.Id, ids, "InProgress", countAttempt: true, error: null);
                return Fail(
                    pullRequest, ids, attemptsUsed, exception.Message, stopRemaining: true, quarantineWorkspace: true,
                    limit: limit);
            }
            catch (RunnerBusyException)
            {
                attempts.Record(agentId, pullRequest.Id, ids, "Pending", countAttempt: false,
                    error: "The runner is busy; retrying in the next cycle.");
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Other runner failures are real, counted attempts.
                attempts.Record(agentId, pullRequest.Id, ids, "InProgress", countAttempt: true, error: null);
                throw;
            }

            attempts.Record(agentId, pullRequest.Id, ids, "InProgress", countAttempt: true, error: null);

            var changed = await git.ChangedFilesAsync(workspacePath, baselineRevision, cancellationToken);
            if (changed.Count == 0)
            {
                return await onNoChanges("the runner made no changes");
            }

            var outOfBounds = FixDecision.OutOfBounds(changed, allowedPaths);
            if (outOfBounds.Count > 0)
            {
                return await DiscardAndFailAsync(pullRequest, ids, attemptsUsed, workspacePath, baselineRevision,
                    $"Changes outside {scope} were discarded: {string.Join(", ", outOfBounds)}.", cancellationToken,
                    limit: limit);
            }

            foreach (var command in new[] { buildCommand, testCommand })
            {
                if (string.IsNullOrWhiteSpace(command))
                {
                    continue;
                }

                var failure = await commands.RunAsync(command, workspacePath, cancellationToken);
                if (failure is not null)
                {
                    return await DiscardAndFailAsync(pullRequest, ids, attemptsUsed, workspacePath, baselineRevision,
                        $"'{command}' failed: {failure}", cancellationToken, limit: limit);
                }
            }

            changed = await git.ChangedFilesAsync(workspacePath, baselineRevision, cancellationToken);
            if (changed.Count == 0)
            {
                return await onNoChanges("no changes remained after build and test");
            }

            outOfBounds = FixDecision.OutOfBounds(changed, allowedPaths);
            if (outOfBounds.Count > 0)
            {
                return await DiscardAndFailAsync(pullRequest, ids, attemptsUsed, workspacePath, baselineRevision,
                    $"Changes outside {scope} were discarded: {string.Join(", ", outOfBounds)}.", cancellationToken,
                    limit: limit);
            }

            await git.CommitAsync(workspacePath, commitMessage, cancellationToken);
            committed = true;
            await git.PushAsync(workspacePath, headBranch, baselineRevision, cancellationToken);
            attempts.Record(agentId, pullRequest.Id, ids, pushedStatus, countAttempt: false, error: null);
            AgentLog.LogOutput(DFLogLevel.INFO, Category,
                $"PR #{number}: pushed fix for {subject} to '{headBranch}'.");
        }
        catch (RunnerBusyException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Agent shutdown: the attempt was not counted, or only once the runner had finished; leave it pending.
            attempts.Record(agentId, pullRequest.Id, ids, "Pending", countAttempt: false, error: "Cancelled by agent shutdown.");
            throw;
        }
        catch (Exception exception)
        {
            // A failed push leaves a local commit; stop so later comments do not push it.
            return await DiscardAndFailAsync(pullRequest, ids, attemptsUsed, workspacePath, baselineRevision,
                exception.Message, cancellationToken, stopRemaining: committed, limit: limit);
        }

        return new CommentResult(FixOutcome.Pushed);
    }

    /// <summary>
    /// Nothing to fix is not an error: the comment is Resolved (not retried), a reply in its thread says the AI
    /// agent found no fix, and the thread is resolved afterwards unless the PR belongs to a master task with sub-tasks.
    /// </summary>
    private async Task<CommentResult> NoChangesAsync(
        StoredAgentPullRequest pullRequest, ReviewComment comment, string reason, CancellationToken cancellationToken)
    {
        AgentLog.LogOutput(DFLogLevel.INFO, Category,
            $"PR #{pullRequest.PullRequest.PullRequestNumber}: comment {comment.Id}: {reason}; nothing to push. " +
            "The review thread is resolved unless this is a master task with sub-tasks.");
        attempts.Record(agentId, pullRequest.Id, [comment.Id], "Resolved", countAttempt: false, error: null);
        if (!string.IsNullOrEmpty(comment.ThreadId))
        {
            // A failed reply must not change the outcome of the comment.
            try
            {
                await resolver.ReplyToThreadAsync(pullRequest, comment.ThreadId, NoFixReplyText, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                    $"PR #{pullRequest.PullRequest.PullRequestNumber}: could not reply in the review thread " +
                    $"for comment {comment.Id}: {exception.Message}");
            }
        }

        return new CommentResult(FixOutcome.NoChanges);
    }

    /// <summary>
    /// Resolves each review thread whose outstanding comments were all handled in this run: pushed, or found to
    /// need no change. A thread with any sibling comment that failed, was skipped for exhausted attempts, or was
    /// not reached stays open. A no-change comment is marked Resolved in the database (it is not retried) and
    /// answered with a reply; its thread is resolved on GitHub too, except when the PR belongs to a master task
    /// that has sub-tasks: then the thread is deliberately left open for a human to close.
    /// A thread containing a retried comment also stays open: an earlier cycle may have handled a sibling (for
    /// example one that made no changes) that later polls no longer return, so this run cannot see it.
    /// </summary>
    private async Task ResolveCompletedThreadsAsync(
        StoredAgentPullRequest pullRequest,
        IReadOnlyList<ReviewComment> comments,
        IReadOnlySet<long> pushedIds,
        IReadOnlySet<long> noChangeIds,
        IReadOnlyDictionary<long, int> priorAttempts,
        IReadOnlyList<ReviewThreadMember>? threadMembers,
        CancellationToken cancellationToken)
    {
        var completedIds = new HashSet<long>(pushedIds);
        if (noChangeIds.Count > 0 && !IsMasterTaskWithSubTasks(pullRequest))
        {
            completedIds.UnionWith(noChangeIds);
        }

        if (completedIds.Count == 0)
        {
            return;
        }

        var number = pullRequest.PullRequest.PullRequestNumber;
        var threads = threadMembers is null
            ? comments
                .Where(c => !string.IsNullOrEmpty(c.ThreadId))
                .GroupBy(c => c.ThreadId, StringComparer.Ordinal)
                .Select(thread => (
                    ThreadId: thread.Key,
                    Members: thread.Select(c => (c.Id, Status: "Actionable")).ToList()))
            : threadMembers
                .Where(c => !string.IsNullOrEmpty(c.ThreadId))
                .GroupBy(c => c.ThreadId, StringComparer.Ordinal)
                .Select(thread => (
                    ThreadId: thread.Key,
                    Members: thread.Select(c => (c.Id, c.Status)).ToList()));
        foreach (var thread in threads)
        {
            if (!thread.Members.Any(c => completedIds.Contains(c.Id)))
            {
                continue;
            }

            var unfinished = thread.Members
                .Where(c => c.Status != "Actionable" || !completedIds.Contains(c.Id))
                .Select(c => c.Id)
                .ToList();
            if (unfinished.Count > 0)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, Category,
                    $"PR #{number}: leaving review thread open; comment(s) {string.Join(", ", unfinished)} not fixed yet.");
                continue;
            }

            var retried = thread.Members
                .Where(c => priorAttempts.GetValueOrDefault(c.Id) > 0)
                .Select(c => c.Id)
                .ToList();
            if (retried.Count > 0)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, Category,
                    $"PR #{number}: leaving review thread open for a human; comment(s) " +
                    $"{string.Join(", ", retried)} were retried and earlier siblings may not have been fixed.");
                continue;
            }

            // A failure to resolve must not turn a pushed fix into a failure.
            await ResolveThreadAsync(
                pullRequest, thread.ThreadId, thread.Members.Select(c => c.Id).ToList(), cancellationToken);
        }
    }

    /// <summary>Fails closed: when the lookup throws, the PR is treated as a master task and its threads stay open.</summary>
    private bool IsMasterTaskWithSubTasks(StoredAgentPullRequest pullRequest)
    {
        if (isMasterTaskWithSubTasks is null)
        {
            return false;
        }

        try
        {
            return isMasterTaskWithSubTasks(pullRequest);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"PR #{pullRequest.PullRequest.PullRequestNumber}: could not check for sub-tasks; " +
                $"leaving no-change threads open: {exception.Message}");
            return true;
        }
    }

    private async Task ResolveThreadAsync(
        StoredAgentPullRequest pullRequest, string threadId, IReadOnlyList<long> commentIds, CancellationToken cancellationToken)
    {
        var number = pullRequest.PullRequest.PullRequestNumber;
        var ids = string.Join(", ", commentIds);
        try
        {
            await resolver.ResolveThreadAsync(pullRequest, threadId, cancellationToken);
            AgentLog.LogOutput(DFLogLevel.INFO, Category, $"PR #{number}: resolved review thread for comment(s) {ids}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category,
                $"PR #{number}: could not resolve review thread for comment(s) {ids}: {exception.Message}");
        }
    }

    private async Task<CommentResult> DiscardAndFailAsync(
        StoredAgentPullRequest pullRequest,
        IReadOnlyCollection<long> ids,
        int attemptsUsed,
        string workspacePath,
        string baselineRevision,
        string error,
        CancellationToken cancellationToken,
        bool stopRemaining = false,
        bool quarantineWorkspace = false,
        int? limit = null)
    {
        try
        {
            await git.DiscardChangesAsync(workspacePath, baselineRevision, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            attempts.Record(agentId, pullRequest.Id, ids, "Pending", countAttempt: false, error: "Cancelled by agent shutdown.");
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The checkout is in an unknown state; do not build later fixes on it.
            error = $"{error} Could not reset the checkout: {exception.Message}";
            stopRemaining = true;
        }

        return Fail(
            pullRequest, ids, attemptsUsed, error, stopRemaining: stopRemaining, quarantineWorkspace: quarantineWorkspace,
            limit: limit);
    }

    private CommentResult Fail(
        StoredAgentPullRequest pullRequest, IReadOnlyCollection<long> ids, int attemptsUsed, string error,
        bool terminal = false, bool stopRemaining = false, bool quarantineWorkspace = false, int? limit = null)
    {
        var subject = ids.Contains(CiFailurePolicy.CiAttemptId) ? "CI fix" : $"comment {string.Join(", ", ids)}";
        AgentLog.LogOutput(DFLogLevel.ERROR, Category,
            $"PR #{pullRequest.PullRequest.PullRequestNumber}: {subject}: {error}");
        var status = terminal ? "Failed" : FixDecision.StatusAfterUnsuccessfulAttempt(attemptsUsed + 1, limit ?? maxAttempts);
        attempts.Record(agentId, pullRequest.Id, ids, status, countAttempt: false, error);
        return new CommentResult(FixOutcome.Failed, error, stopRemaining, quarantineWorkspace);
    }

    private sealed record CommentResult(
        FixOutcome Outcome, string? Error = null, bool StopRemaining = false, bool QuarantineWorkspace = false);
}
