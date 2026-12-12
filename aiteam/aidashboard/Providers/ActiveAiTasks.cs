using AiTeam.Configuration;
using AiTeam.Tasks;

/// <summary>
/// A task as the dashboard shows it. <see cref="Status"/> is the readable flow step name, <see cref="StatusKey"/> the
/// step key; <see cref="Labels"/> are the flag keys and <see cref="FlagNames"/> their readable names.
/// </summary>
public sealed record ActiveAiTask(string Key, string Summary, string Status, string Description,
    IReadOnlyList<string> Labels, int? ReviewResolved = null, int? ReviewTotal = null)
{
    public string StatusKey { get; init; } = string.Empty;
    public IReadOnlyList<string> FlagNames { get; init; } = [];
    public string? JiraKey { get; init; }
    public string? ParentKey { get; init; }
    public string ProjectKey => TaskKeys.ProjectOf(Key);
}

public interface IActiveAiTaskService
{
    /// <summary>
    /// The newest tasks of the configured projects that are not in a Done step (at most <c>MaxTasks</c>), leaving out
    /// the <paramref name="excludedProjects"/> (the dashboard's project filter).
    /// </summary>
    Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null);

    /// <summary>The number of tasks <see cref="GetActiveAsync"/> would return without the <c>MaxTasks</c> cap.</summary>
    Task<int> CountActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null);

    /// <summary>A task of the configured projects in any step, or null when it does not exist or is out of scope.</summary>
    Task<ActiveAiTask?> FindAsync(string key, CancellationToken cancellationToken);
}

// Reads the tasks from the task store: at most 5 tasks of the configured projects, filtered only by flow step
// (Dashboard.ActiveStatuses, step keys or names; empty = every step that is not in the Done category), ordered by most
// recently updated first (ties broken by task key ascending).
public sealed class ActiveAiTaskService(
    ITaskStore store, IntegrationSettings settings, Func<IReadOnlyList<string>> projectKeys) : IActiveAiTaskService
{
    public const int MaxTasks = 5;

    public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null)
    {
        var tasks = Query(excludedProjects, MaxTasks);
        if (tasks.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<ActiveAiTask>>([]);
        }

        var steps = store.GetSteps();
        var flags = FlagNames();
        return Task.FromResult<IReadOnlyList<ActiveAiTask>>(tasks.Select(task => Map(task, steps, flags)).ToList());
    }

    public Task<int> CountActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null) =>
        Task.FromResult(Query(excludedProjects, null).Count);

    private IReadOnlyList<WorkTask> Query(IReadOnlyCollection<string>? excludedProjects, int? limit)
    {
        var keys = projectKeys()
            .Where(key => excludedProjects is null || !excludedProjects.Contains(key, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var configured = settings.Dashboard.ActiveStatuses;
        var allowed = store.GetSteps()
            .Where(step => configured.Any(status =>
                string.Equals(status.Trim(), step.Key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status.Trim(), step.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(step => step.Key)
            .ToList();
        if (configured.Count > 0 && allowed.Count == 0)
        {
            return [];
        }

        return store.Search(new TaskQuery(keys)
        {
            Steps = allowed,
            ExcludedCategories = [TaskStepCategory.Done],
            Order = TaskOrder.UpdatedDescending,
            Limit = limit
        });
    }

    public Task<ActiveAiTask?> FindAsync(string key, CancellationToken cancellationToken)
    {
        if (!TaskKeys.IsValid(key) || store.Find(key) is not { } task ||
            !projectKeys().Contains(task.ProjectKey, StringComparer.OrdinalIgnoreCase))
        {
            return Task.FromResult<ActiveAiTask?>(null);
        }

        return Task.FromResult<ActiveAiTask?>(Map(task, store.GetSteps(), FlagNames()));
    }

    private Dictionary<string, string> FlagNames() =>
        store.GetFlags().ToDictionary(flag => flag.Key, flag => flag.Name, StringComparer.Ordinal);

    internal static ActiveAiTask Map(
        WorkTask task, IReadOnlyList<TaskFlowStep> steps, IReadOnlyDictionary<string, string> flagNames) =>
        new(task.Key, task.Title,
            steps.FirstOrDefault(step => step.Key == task.StepKey)?.Name ?? task.StepKey,
            task.Description, task.Flags)
        {
            StatusKey = task.StepKey,
            FlagNames = task.Flags.Select(flag => flagNames.GetValueOrDefault(flag, flag)).ToList(),
            JiraKey = task.JiraKey,
            ParentKey = task.ParentKey
        };
}
