using System.Text.RegularExpressions;
using AiAgent.Core;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// Labels a task with the key of every task that blocks it and is not done yet, and removes that label again once the
/// blocker reaches a Done-category step. Only labels created by this synchronizer are removed.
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
            var current = issue.Labels.ToHashSet(StringComparer.Ordinal);
            var managed = issue.BlockerManagedLabels.ToHashSet(StringComparer.Ordinal);
            try
            {
                foreach (var label in desired.Except(current))
                {
                    await tasks.AddBlockerLabelAsync(issue.Key, label, cancellationToken);
                    AgentLog.LogOutput(DFLogLevel.INFO, "ScrumMaster", $"Labelled {issue.Key} as blocked by {label}.");
                }

                foreach (var label in managed.Except(desired))
                {
                    await tasks.RemoveBlockerLabelAsync(issue.Key, label, cancellationToken);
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
