using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

/// <summary>
/// Adds "solved/total" review comment counts and the automatic-merge status to the tasks in the In Review flow step.
/// </summary>
public static class ActiveAiTaskReviewCounts
{
    public static IReadOnlyList<ActiveAiTask> Enrich(
        IReadOnlyList<ActiveAiTask> tasks, string inReviewStep, IReviewCommentCountRepository repository)
    {
        var inReview = tasks
            .Where(t => string.Equals(t.StatusKey, inReviewStep, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Key)
            .ToList();
        if (inReview.Count == 0)
        {
            return tasks;
        }

        IReadOnlyDictionary<string, (int Resolved, int Total)> counts;
        try
        {
            counts = repository.GetCounts(inReview);
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "ActiveAiTasks", $"Review comment counts failed: {ex.Message}");
            return tasks;
        }

        // The automatic-merge status is optional: a failure (for example before the migration ran) keeps the counts.
        IReadOnlyDictionary<string, string> blocked;
        try
        {
            blocked = repository.GetAutoMergeBlocked(inReview);
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.WARNING, "ActiveAiTasks", $"Automatic-merge status failed: {ex.Message}");
            blocked = new Dictionary<string, string>();
        }

        return tasks
            .Select(t =>
            {
                if (!inReview.Contains(t.Key))
                {
                    return t;
                }

                var result = counts.TryGetValue(t.Key, out var c) && c.Total > 0
                    ? t with { ReviewResolved = c.Resolved, ReviewTotal = c.Total }
                    : t;
                return blocked.TryGetValue(t.Key, out var reason) ? result with { AutoMergeBlocked = reason } : result;
            })
            .ToArray();
    }
}
