using AiAgent.Core;
using AiAgent.Repositories;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Jira;

/// <summary>Moves In Review issues to Done once every agent_pull_requests row of the issue is merged.</summary>
internal sealed class PullRequestCloser(
    JiraCapabilityConfig configuration,
    IJiraClient jira,
    IAgentPullRequestRepository pullRequests,
    Func<AgentPullRequestRecord, CancellationToken, Task<bool>> isMerged,
    AiAgent.Metrics.RecordRun? record = null)
{
    /// <summary>Issues without a stored pull request are left untouched. Returns the keys moved to Done.</summary>
    public async Task<IReadOnlyList<string>> CloseMergedAsync(
        string jiraProjectKey, CancellationToken cancellationToken)
    {
        var issues = await jira.SearchAsync(
            $"project = \"{JiraQuery.EscapeJql(jiraProjectKey)}\" " +
            $"AND status = \"{JiraQuery.EscapeJql(configuration.InReviewStatus)}\" ORDER BY created ASC",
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
                    await jira.TransitionToAsync(issue.Key, configuration.DoneStatus, cancellationToken);
                    run.Succeed();
                });
                closed.Add(issue.Key);
                AgentLog.LogOutput(
                    DFLogLevel.INFO, "JiraCloser",
                    $"Moved {issue.Key} to {configuration.DoneStatus}: all pull requests are merged.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(
                    DFLogLevel.ERROR, "JiraCloser", $"Could not check pull requests for {issue.Key}: {exception.Message}");
            }
        }

        return closed;
    }
}
