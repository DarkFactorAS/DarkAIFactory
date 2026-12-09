using AiAgent.Capabilities.Review;
using AiAgent.Core;
using AiAgent.Metrics;
using AiAgent.GitHub;
using AiAgent.Repositories;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Merge;

/// <summary>
/// Carries out merges requested from the dashboard (the merge button on the task card): handles issues carrying the
/// merge-requested label, brings the head branch up to date (resolving conflicts through the runner in 'merge' mode)
/// and merges the pull requests. The automatic merge when a pull request is ready stays in the Review capability.
/// </summary>
public sealed class MergeCapability(
    ReviewOptions options,
    IAgentPullRequestRepository pullRequests,
    IReviewAttemptStore attempts,
    IGitRunner gitRunner,
    RunnerClient runnerClient,
    HttpMessageHandler? gitHubHandler = null,
    Uri? gitHubApiUrl = null,
    Func<ITaskTracker>? createTaskTracker = null,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null) : IAgentCapability
{
    private const string Category = "Merge";

    public AgentCapabilityKind Kind => AgentCapabilityKind.Merge;

    private static string ProjectKeyOf(string issueKey)
    {
        var dash = issueKey.LastIndexOf('-');
        return dash > 0 ? issueKey[..dash] : issueKey;
    }

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        if (createTaskTracker is null || string.IsNullOrWhiteSpace(options.MergeRequestedLabel) ||
            context.ProjectKeys.Count == 0)
        {
            return;
        }

        // A merge request needs every row of its issue, including rows merged earlier, to confirm the merge.
        var allRows = pullRequests.GetAllStored().Where(stored => context.ProjectKeys.Contains(
            ProjectKeyOf(stored.PullRequest.JiraKey), StringComparer.OrdinalIgnoreCase)).ToList();

        using var client = new ReviewGitHubClient(
            options.RepositoryToken, options.ReviewerLogin, options.MaxAttempts, attempts, gitHubHandler, gitHubApiUrl);
        await HandleMergeRequestsAsync(context, client, allRows, cancellationToken);
    }

    private async Task HandleMergeRequestsAsync(
        AgentContext context, ReviewGitHubClient client, IReadOnlyList<StoredAgentPullRequest> allRows,
        CancellationToken cancellationToken)
    {
        ITaskTracker? jira = null;
        try
        {
            jira = createTaskTracker!();
            var issues = await jira.SearchAsync(
                new TaskQuery(context.ProjectKeys)
                {
                    RequiredFlags = [options.MergeRequestedLabel],
                    RequireJiraLabelsSynced = true,
                    Order = TaskOrder.UpdatedAscending
                },
                cancellationToken);
            foreach (var issue in issues)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var claim = context.ClaimLock.TryAcquire(context.AgentId, issue.Key);
                if (claim is null)
                {
                    Log($"{issue.Key}: merge request skipped; the issue is claimed elsewhere.");
                    continue;
                }

                try
                {
                    var rows = allRows.Where(stored =>
                        string.Equals(stored.PullRequest.JiraKey, issue.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                    var openRows = rows.Where(stored => stored.State == PullRequestState.Open).ToList();
                    var handler = new MergeRequestHandler(
                        options, client, gitRunner,
                        new ReviewCapability.RunnerFixRunner(runnerClient, context.Agent, options, RunnerModes.Merge),
                        pullRequests, context.Rules.For(CapabilityRulesets.MergeMergeConflict));
                    MergeRequestResult? result = null;
                    await (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance)
                        .Bind(context, Kind)(issue.Key, async run =>
                        {
                            result = await MergeIssueAsync(handler, issue.Key, rows, openRows, cancellationToken);
                            switch (result.Outcome)
                            {
                                case MergeRequestOutcome.Merged:
                                    run.Succeed();
                                    break;
                                case MergeRequestOutcome.Failed:
                                    run.Fail(result.Reason ?? "The merge request failed.");
                                    break;
                                default:
                                    // Waiting for checks: a push is work, a plain wait is not.
                                    if (result.Pushed) run.Succeed(); else run.Discard();
                                    break;
                            }
                        });
                    if (result is { Outcome: MergeRequestOutcome.Merged })
                    {
                        await jira.RemoveLabelAsync(issue.Key, options.MergeRequestedLabel, cancellationToken);
                    }
                    else if (result is { Outcome: MergeRequestOutcome.Failed } failed)
                    {
                        await FailMergeRequestAsync(jira, issue.Key, failed.Reason, cancellationToken);
                    }
                }
                catch (RunnerBusyException)
                {
                    Log("The runner is busy; retrying the merge request in the next cycle.");
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    AgentLog.LogOutput(DFLogLevel.ERROR, Category, $"{issue.Key}: merge request failed: {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, Category, $"Could not process merge requests: {exception.Message}");
        }
        finally
        {
            (jira as IDisposable)?.Dispose();
        }
    }

    /// <summary>
    /// Merges an issue's pull requests. Only the open rows are polled on GitHub; rows already stored as merged or
    /// closed are terminal and decide the result from the persisted state.
    /// </summary>
    private static async Task<MergeRequestResult> MergeIssueAsync(
        MergeRequestHandler handler, string issueKey, IReadOnlyList<StoredAgentPullRequest> rows,
        IReadOnlyList<StoredAgentPullRequest> openRows, CancellationToken cancellationToken)
    {
        var closed = rows.Where(stored => stored.State == PullRequestState.Closed).ToList();
        if (closed.Count > 0)
        {
            var numbers = string.Join(", ", closed.Select(stored => $"#{stored.PullRequest.PullRequestNumber}"));
            return new MergeRequestResult(
                MergeRequestOutcome.Failed, $"{issueKey}: pull request(s) {numbers} were closed without being merged.");
        }

        if (openRows.Count == 0)
        {
            return rows.Count > 0 && rows.All(stored => stored.State == PullRequestState.Merged)
                ? new MergeRequestResult(MergeRequestOutcome.Merged)
                : new MergeRequestResult(MergeRequestOutcome.Failed, "There is no open pull request to merge.");
        }

        return await handler.HandleAsync(issueKey, openRows, cancellationToken);
    }

    private async Task FailMergeRequestAsync(
        ITaskTracker jira, string issueKey, string? reason, CancellationToken cancellationToken)
    {
        await jira.AddLabelAsync(issueKey, options.FailureLabel, cancellationToken);
        await jira.RemoveLabelAsync(issueKey, options.MergeRequestedLabel, cancellationToken);
        await jira.AddCommentAsync(
            issueKey,
            $"The requested merge was not completed: {reason ?? "unknown reason"}\n" +
            $"The `{options.FailureLabel}` label was added. Remove it and request the merge again after resolving the problem.",
            cancellationToken);
    }

    private static void Log(string message) => AgentLog.LogOutput(DFLogLevel.INFO, Category, message);
}
