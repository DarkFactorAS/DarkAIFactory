using AiTeam.Tasks;

/// <summary>Weighted progress of a task's subtasks: the average of a per-step weight, 0-100.</summary>
public static class SubtaskProgress
{
    /// <summary>Average weight of the subtasks rounded half up; 0 when there are none.</summary>
    public static int Calculate(IEnumerable<ActiveAiSubtask> subtasks)
    {
        var weights = subtasks.Select(Weight).ToList();
        return weights.Count == 0 ? 0 : (int)Math.Round(weights.Average(), MidpointRounding.AwayFromZero);
    }

    internal static int Weight(ActiveAiSubtask subtask)
    {
        if (subtask.Done)
        {
            return 100;
        }

        var key = string.IsNullOrWhiteSpace(subtask.StatusKey) ? subtask.Status : subtask.StatusKey;
        var weight = (key ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "backlog" or "todo" => 0,
            "selected" => 25,
            "inprogress" => 50,
            "inreview" => 75,
            "done" => 100,
            _ => -1
        };
        if (weight >= 0)
        {
            return weight;
        }

        return subtask.Category switch
        {
            TaskStepCategory.Done => 100,
            TaskStepCategory.InProgress => 50,
            _ => 0
        };
    }
}
