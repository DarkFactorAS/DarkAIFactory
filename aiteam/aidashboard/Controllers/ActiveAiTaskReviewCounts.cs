using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

/// <summary>Adds "solved/total" review comment counts to the tasks that are in the In Review flow step.</summary>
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
            DFLogger.LogOutput(DFLogLevel.ERROR, "ActiveAiTasks", $"Review comment counts failed: {ex.Message}");
            return tasks;
        }

        return tasks
            .Select(t => inReview.Contains(t.Key) && counts.TryGetValue(t.Key, out var c) && c.Total > 0
                ? t with { ReviewResolved = c.Resolved, ReviewTotal = c.Total }
                : t)
            .ToArray();
    }
}
