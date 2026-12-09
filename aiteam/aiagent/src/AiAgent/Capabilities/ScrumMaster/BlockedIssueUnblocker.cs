using AiAgent.Core;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// Moves tasks of one flow step to its <c>auto_advance_to</c> step once all their blockers are done
/// (<see cref="TaskAutoAdvance.BlockersDone"/>). Tasks without blockers, failed or ignored tasks are left alone.
/// </summary>
internal sealed class BlockedIssueUnblocker(
    ScrumMasterConfig configuration, ITaskTracker tasks, AiAgent.Metrics.RecordRun? record = null)
{
    public async Task<IReadOnlyList<string>> UnblockAsync(
        string projectKey, string sourceStep, string targetStep, CancellationToken cancellationToken,
        IReadOnlySet<string>? skip = null)
    {
        var issues = await tasks.SearchAsync(
            TaskQuery.ForProject(projectKey) with
            {
                Steps = [sourceStep],
                ExcludeEpics = true,
                RequireJiraLabelsSynced = true
            },
            cancellationToken);
        var moved = new List<string>();
        foreach (var issue in issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skip?.Contains(issue.Key) == true ||
                issue.Blockers.Count == 0 ||
                issue.Labels.Contains(configuration.IgnoredLabel) ||
                issue.Labels.Contains(configuration.FailureLabel) ||
                JiraWorkflowRules.OpenBlockersByCategory(issue.Blockers).Count > 0)
            {
                continue;
            }

            try
            {
                await (record ?? AiAgent.Metrics.NullAgentRunRecorder.Record)(issue.Key, async run =>
                {
                    await tasks.TransitionToAsync(issue.Key, targetStep, cancellationToken);
                    run.Succeed();
                });
                moved.Add(issue.Key);
                AgentLog.LogOutput(
                    DFLogLevel.INFO, "ScrumMaster",
                    $"Moved {issue.Key} from {sourceStep} to {targetStep}: all blocking tasks are in a Done-category step.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, "ScrumMaster", $"Could not move {issue.Key}: {exception.Message}");
            }
        }

        return moved;
    }
}
