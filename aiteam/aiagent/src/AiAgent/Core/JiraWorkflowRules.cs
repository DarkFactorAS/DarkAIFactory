using System.Text.RegularExpressions;

namespace AiAgent.Core;

/// <summary>A task that blocks another task ("blocks" link) and its current flow step.</summary>
internal sealed record JiraBlocker(string Key, string StatusName);

/// <summary>Workflow rules shared by the capabilities.</summary>
internal static partial class JiraWorkflowRules
{
    /// <summary>
    /// Name of the integration branch of a parent task. Sub-tasks branch off it and their pull requests
    /// target it, so the parent's changes are assembled on one branch and reviewed as a whole.
    /// Uses the "aiagent/parent/" prefix, not the legacy "ai-agent/" prefix.
    /// </summary>
    public static string ParentBranchName(string parentKey) =>
        $"aiagent/parent/{BranchUnsafe().Replace(parentKey.Trim(), "-")}";

    /// <summary>Returns the blockers that are not in the done status. Unknown statuses count as open.</summary>
    public static IReadOnlyList<JiraBlocker> OpenBlockers(IEnumerable<JiraBlocker> blockers, string doneStatus) =>
        blockers
            .Where(blocker => !string.Equals(blocker.StatusName, doneStatus, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    public static string DescribeBlockers(IEnumerable<JiraBlocker> blockers) =>
        string.Join(", ", blockers.Select(blocker =>
            blocker.StatusName.Length == 0 ? blocker.Key : $"{blocker.Key} ({blocker.StatusName})"));

    [GeneratedRegex(@"[^\w.-]", RegexOptions.CultureInvariant)]
    private static partial Regex BranchUnsafe();
}
