using AiAgent.Core;
using AiAgent.Repositories;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// For Done tasks flagged <see cref="WontFixLabel"/> (set by the dashboard's Won't Fix button): closes the open pull
/// requests of the task and deletes the branches the agent created for them. Failures never block the transition;
/// the task is retried every cycle until <see cref="CleanedLabel"/> is set.
/// </summary>
internal sealed class WontFixCleanup(
    ITaskTracker tasks,
    IAgentPullRequestRepository pullRequests,
    IPullRequestCleaner cleaner,
    string token)
{
    public const string WontFixLabel = "aiagent-wontfix";
    public const string CleanedLabel = "aiagent-wontfix-cleaned";
    public const string FailedLabel = "aiagent-wontfix-cleanup-failed";

    public async Task<IReadOnlyList<string>> RunAsync(string projectKey, string doneStep, CancellationToken cancellationToken)
    {
        var issues = await tasks.SearchAsync(
            TaskQuery.ForProject(projectKey) with
            {
                Steps = [doneStep],
                RequiredFlags = [WontFixLabel],
                ExcludedFlags = [CleanedLabel]
            },
            cancellationToken);
        if (issues.Count == 0)
        {
            return [];
        }

        var byKey = pullRequests.GetAllStored()
            .ToLookup(stored => stored.PullRequest.JiraKey, StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<string>();
        foreach (var issue in issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (issue.Labels.Contains(PullRequestTrackingRecovery.PendingLabel, StringComparer.OrdinalIgnoreCase))
            {
                continue; // The stored pull request set may be incomplete until recovery finishes.
            }

            var lines = new List<string>();
            string? failure = null;
            foreach (var stored in byKey[issue.Key])
            {
                if (stored.State == PullRequestState.Merged)
                {
                    continue;
                }

                try
                {
                    var result = await cleaner.CloseAndDeleteBranchAsync(token, stored.PullRequest, cancellationToken);
                    lines.Add($"- {stored.PullRequest.PullRequestUrl}: {result}");
                    if (stored.State == PullRequestState.Open)
                    {
                        // The cleaner leaves a pull request that GitHub reports as merged untouched; keep that state.
                        var merged = result.Contains("is merged and was left alone", StringComparison.OrdinalIgnoreCase);
                        pullRequests.MarkState(stored.Id, merged ? PullRequestState.Merged : PullRequestState.Closed);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failure = $"- {stored.PullRequest.PullRequestUrl}: {exception.Message}";
                    break;
                }
            }

            if (failure is not null)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, "ScrumMaster", $"Won't Fix cleanup of {issue.Key} failed: {failure}");
                if (!issue.Labels.Contains(FailedLabel, StringComparer.OrdinalIgnoreCase))
                {
                    await tasks.AddLabelAsync(issue.Key, FailedLabel, cancellationToken);
                    await tasks.AddCommentAsync(issue.Key,
                        "Won't Fix: could not close the pull request or delete its branch. It is retried automatically.\n" + failure,
                        cancellationToken);
                }

                continue;
            }

            if (lines.Count > 0)
            {
                await tasks.AddCommentAsync(issue.Key, "Won't Fix cleanup on GitHub:\n" + string.Join('\n', lines), cancellationToken);
            }

            if (issue.Labels.Contains(FailedLabel, StringComparer.OrdinalIgnoreCase))
            {
                await tasks.RemoveLabelAsync(issue.Key, FailedLabel, cancellationToken);
            }

            await tasks.AddLabelAsync(issue.Key, CleanedLabel, cancellationToken);
            cleaned.Add(issue.Key);
        }

        return cleaned;
    }
}
