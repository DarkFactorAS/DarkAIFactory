using AiAgent.Core;
using AiAgent.Repositories;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// Moves tasks of one flow step to its <c>auto_advance_to</c> step (In Review → Done by default) once every
/// agent_pull_requests row of the task is merged (<see cref="TaskAutoAdvance.PullRequestsMerged"/>).
/// </summary>
internal sealed class PullRequestCloser(
    ITaskTracker jira,
    IAgentPullRequestRepository pullRequests,
    Func<AgentPullRequestRecord, CancellationToken, Task<bool>> isMerged,
    AiAgent.Metrics.RecordRun? record = null,
    Func<string, string?>? resolveWebsite = null)
{
    /// <summary>Issues without a stored pull request are left untouched. Returns the keys moved to Done.</summary>
    public async Task<IReadOnlyList<string>> CloseMergedAsync(
        string projectKey, string sourceStep, string targetStep, CancellationToken cancellationToken,
        IReadOnlySet<string>? skip = null)
    {
        var issues = await jira.SearchAsync(
            TaskQuery.ForProject(projectKey) with
            {
                Steps = [sourceStep],
                RequireJiraLabelsSynced = true
            },
            cancellationToken);
        if (issues.Count == 0)
        {
            return [];
        }

        // Every row of the issue counts, including merged and closed ones; only open rows are checked on GitHub.
        var byKey = pullRequests.GetAllStored()
            .ToLookup(stored => stored.PullRequest.JiraKey, StringComparer.OrdinalIgnoreCase);
        var closed = new List<string>();
        foreach (var issue in issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skip?.Contains(issue.Key) == true)
            {
                continue;
            }

            if (issue.Labels.Contains(PullRequestTrackingRecovery.PendingLabel, StringComparer.OrdinalIgnoreCase))
            {
                // Tracking recovery has not yet persisted every pull request URL; the stored set may be incomplete.
                continue;
            }

            try
            {
                var records = byKey[issue.Key].ToList();
                if (records.Count == 0)
                {
                    continue;
                }

                var allMerged = true;
                foreach (var stored in records)
                {
                    if (stored.State == PullRequestState.Merged)
                    {
                        continue;
                    }

                    // Closed without merging: still blocks Done, as before. Only open rows need a GitHub check.
                    if (stored.State == PullRequestState.Closed
                        || !await isMerged(stored.PullRequest, cancellationToken))
                    {
                        allMerged = false;
                        break;
                    }

                    // Merged on GitHub: store it so the row is never checked again.
                    pullRequests.MarkState(stored.Id, PullRequestState.Merged);
                }

                if (!allMerged)
                {
                    continue;
                }

                await (record ?? AiAgent.Metrics.NullAgentRunRecorder.Record)(issue.Key, async run =>
                {
                    await jira.TransitionToAsync(issue.Key, targetStep, cancellationToken);
                    await TryPostTestLinkAsync(issue, projectKey, cancellationToken);
                    run.Succeed();
                });
                closed.Add(issue.Key);
                AgentLog.LogOutput(
                    DFLogLevel.INFO, "ScrumMaster",
                    $"Moved {issue.Key} from {sourceStep} to {targetStep}: all pull requests are merged.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(
                    DFLogLevel.ERROR, "ScrumMaster", $"Could not check pull requests for {issue.Key}: {exception.Message}");
            }
        }

        return closed;
    }

    /// <summary>Main tasks only; a failure here is logged and never blocks the move to Done.</summary>
    private async Task TryPostTestLinkAsync(TrackedIssue issue, string projectKey, CancellationToken cancellationToken)
    {
        if (issue.ParentKey != null)
        {
            return;
        }

        try
        {
            var url = resolveWebsite?.Invoke(projectKey);
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            await jira.AddCommentAsync(
                issue.Key, $"The changes can be tested at {url} after the next deploy.", cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(
                DFLogLevel.WARNING, "ScrumMaster",
                $"Could not post the test link comment on {issue.Key}: {exception.Message}");
        }
    }
}
