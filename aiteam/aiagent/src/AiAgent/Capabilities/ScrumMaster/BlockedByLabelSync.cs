using System.Text.RegularExpressions;
using AiAgent.Core;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// Labels a task with the key of every task that blocks it and is not done yet, and removes that label again once the
/// blocker reaches a Done-category step. Only labels equal to the key of a task that is linked as a blocker of the
/// task being synced are managed; any other label (workflow or user-applied, even if shaped like a task key) is never
/// touched.
/// </summary>
internal sealed partial class BlockedByLabelSync(ITaskTracker tasks)
{
    public static bool IsBlockerLabel(string label) => BlockerLabelPattern().IsMatch(label);

    public async Task SyncAsync(string projectKey, CancellationToken cancellationToken)
    {
        var issues = await tasks.SearchAsync(
            TaskQuery.ForProject(projectKey) with
            {
                RequireJiraLabelsSynced = true
            },
            cancellationToken);
        foreach (var issue in issues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var desired = JiraWorkflowRules.OpenBlockersByCategory(issue.Blockers)
                .Select(blocker => blocker.Key)
                .Where(IsBlockerLabel)
                .ToHashSet(StringComparer.Ordinal);
            var linked = issue.Blockers.Select(blocker => blocker.Key).Where(IsBlockerLabel)
                .ToHashSet(StringComparer.Ordinal);
            var current = issue.Labels.Where(linked.Contains).ToHashSet(StringComparer.Ordinal);
            try
            {
                foreach (var label in desired.Except(current))
                {
                    await tasks.AddLabelAsync(issue.Key, label, cancellationToken);
                    AgentLog.LogOutput(DFLogLevel.INFO, "ScrumMaster", $"Labelled {issue.Key} as blocked by {label}.");
                }

                foreach (var label in current.Except(desired))
                {
                    await tasks.RemoveLabelAsync(issue.Key, label, cancellationToken);
                    AgentLog.LogOutput(DFLogLevel.INFO, "ScrumMaster", $"Removed blocked-by label {label} from {issue.Key}.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, "ScrumMaster", $"Could not sync blocked-by labels of {issue.Key}: {exception.Message}");
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*-\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex BlockerLabelPattern();
}
