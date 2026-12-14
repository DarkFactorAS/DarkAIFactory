using AiTeam.Configuration;
using AiTeam.Tasks;

/// <summary>
/// A task as the dashboard shows it. <see cref="Status"/> is the readable flow step name, <see cref="StatusKey"/> the
/// step key; <see cref="Labels"/> are the flag keys and <see cref="FlagNames"/> their readable names.
/// </summary>
public sealed record ActiveAiTask(string Key, string Summary, string Status, string Description,
    IReadOnlyList<string> Labels, int? ReviewResolved = null, int? ReviewTotal = null)
{
    /// <summary>The flag keys under the name the client helpers (sparringState(task.flags)) expect; same as <see cref="Labels"/>.</summary>
    public IReadOnlyList<string> Flags => Labels;

    public string StatusKey { get; init; } = string.Empty;
    public IReadOnlyList<string> FlagNames { get; init; } = [];
    public string? JiraKey { get; init; }
    public string? ParentKey { get; init; }

    /// <summary>UTC ISO 8601 time since which the task waits for a human, or null. For a mastertask: the oldest
    /// waiting subtask's value, falling back to its own.</summary>
    public string? WaitingSince { get; init; }

    /// <summary>Why the ready pull request is not merged automatically (agent_pull_requests.auto_merge_blocked).</summary>
    public string? AutoMergeBlocked { get; init; }

    public string ProjectKey => TaskKeys.ProjectOf(Key);
    public int SubtaskTotal { get; init; }
    public int SubtaskDone { get; init; }

    /// <summary>Weighted subtask progress 0-100 (see <see cref="SubtaskProgress"/>); 0 without subtasks.</summary>
    public int SubtaskPercent { get; init; }
    public IReadOnlyList<ActiveAiSubtask> Subtasks { get; init; } = [];
}

/// <summary>A subtask shown under its parent card. <see cref="Done"/> is true when its step is in the Done category;
/// <see cref="Flags"/> are its flag keys (DFAI-349: the UI shows "Merge requested" for the merge-requested flag).</summary>
public sealed record ActiveAiSubtask(string Key, string Summary, string Status, string StatusKey, bool Done,
    IReadOnlyList<string>? Flags = null)
{
    /// <summary>The step category, used for the progress weight when the step key is not a default one.</summary>
    public TaskStepCategory? Category { get; init; }

    /// <summary>UTC ISO 8601 time since which the subtask waits for a human, or null.</summary>
    public string? WaitingSince { get; init; }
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

// Reads the tasks from the task store: at most 50 tasks of the configured projects, filtered only by flow step
// (Dashboard.ActiveStatuses, step keys or names; empty = every step that is not in the Done category), the 50 most
// recently updated tasks are chosen, then shown in a stable order by task key (project key, then the number, so
// DFAI-9 comes before DFAI-10).
public sealed class ActiveAiTaskService(
    ITaskStore store, IntegrationSettings settings, Func<IReadOnlyList<string>> projectKeys) : IActiveAiTaskService
{
    public const int MaxTasks = 50;

    public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null)
    {
        var keys = ProjectKeys(excludedProjects);
        var tasks = Query(keys, MaxTasks);
        if (tasks.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<ActiveAiTask>>([]);
        }

        var steps = store.GetSteps();
        var flags = FlagNames();
        var children = SubtasksOf(tasks, keys, steps);
        var ordered = tasks.Select(task => WithSubtasks(Map(task, steps, flags), children)).ToList();
        ordered.Sort(CompareByKey);
        return Task.FromResult<IReadOnlyList<ActiveAiTask>>(ordered);
    }

    public Task<int> CountActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null) =>
        Task.FromResult(Query(ProjectKeys(excludedProjects), null).Count);

    private IReadOnlyList<string> ProjectKeys(IReadOnlyCollection<string>? excludedProjects) =>
        projectKeys()
            .Where(key => excludedProjects is null || !excludedProjects.Contains(key, StringComparer.OrdinalIgnoreCase))
            .ToList();

    private IReadOnlyList<WorkTask> Query(IReadOnlyList<string> keys, int? limit)
    {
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

    internal static int CompareByKey(ActiveAiTask left, ActiveAiTask right)
    {
        var byProject = string.Compare(left.ProjectKey, right.ProjectKey, StringComparison.OrdinalIgnoreCase);
        if (byProject != 0)
        {
            return byProject;
        }

        var leftNumber = NumberOf(left.Key);
        var rightNumber = NumberOf(right.Key);
        return leftNumber is { } l && rightNumber is { } r && l != r
            ? l.CompareTo(r)
            : string.CompareOrdinal(left.Key, right.Key);
    }

    private static long? NumberOf(string key)
    {
        var dash = key.LastIndexOf('-');
        return dash >= 0 && long.TryParse(key[(dash + 1)..], out var number) ? number : null;
    }

    public Task<ActiveAiTask?> FindAsync(string key, CancellationToken cancellationToken)
    {
        if (!TaskKeys.IsValid(key) || store.Find(key) is not { } task ||
            !projectKeys().Contains(task.ProjectKey, StringComparer.OrdinalIgnoreCase))
        {
            return Task.FromResult<ActiveAiTask?>(null);
        }

        var steps = store.GetSteps();
        var children = SubtasksOf([task], projectKeys(), steps);
        return Task.FromResult<ActiveAiTask?>(WithSubtasks(Map(task, steps, FlagNames()), children));
    }

    // Subtasks come from the store (not the visible cards), so Done subtasks count too. Only in-scope projects.
    private ILookup<string, ActiveAiSubtask> SubtasksOf(
        IReadOnlyList<WorkTask> parents, IReadOnlyList<string> scope, IReadOnlyList<TaskFlowStep> steps)
    {
        if (parents.Count == 0 || scope.Count == 0)
        {
            return Array.Empty<WorkTask>().ToLookup(t => string.Empty, t => ToSubtask(t, steps));
        }

        var parentKeys = parents.Select(parent => parent.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return store.Search(new TaskQuery(scope))
            .Where(child => child.IsSubTask && child.ParentKey is { } parent && parentKeys.Contains(parent))
            .OrderBy(child => child.Key, Comparer<string>.Create((a, b) => CompareKeys(a, b)))
            .ToLookup(child => child.ParentKey!, child => ToSubtask(child, steps), StringComparer.OrdinalIgnoreCase);
    }

    internal static int CompareKeys(string left, string right)
    {
        var leftNumber = NumberOf(left);
        var rightNumber = NumberOf(right);
        return leftNumber is { } l && rightNumber is { } r && l != r
            ? l.CompareTo(r)
            : string.CompareOrdinal(left, right);
    }

    internal static ActiveAiSubtask ToSubtask(WorkTask task, IReadOnlyList<TaskFlowStep> steps)
    {
        var step = steps.FirstOrDefault(s => s.Key == task.StepKey);
        return new ActiveAiSubtask(task.Key, task.Title, step?.Name ?? task.StepKey, task.StepKey,
            step?.Category == TaskStepCategory.Done, task.Flags.ToList())
            { Category = step?.Category, WaitingSince = FormatWaitingSince(task.WaitingSince) };
    }

    /// <summary>Formats a stored timestamp (UTC) as an ISO 8601 string with a Z suffix; null stays null.</summary>
    internal static string? FormatWaitingSince(DateTime? value) => value is { } time
        ? (time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc))
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)
        : null;

    internal static ActiveAiTask WithSubtasks(ActiveAiTask task, ILookup<string, ActiveAiSubtask> children)
    {
        var subtasks = children[task.Key].ToList();
        return subtasks.Count == 0
            ? task
            : task with { WaitingSince = subtasks.Where(s => s.WaitingSince is not null).Select(s => s.WaitingSince)
                    .Min(StringComparer.Ordinal) ?? task.WaitingSince,
                Subtasks = subtasks, SubtaskTotal = subtasks.Count, SubtaskDone = subtasks.Count(s => s.Done),
                SubtaskPercent = SubtaskProgress.Calculate(subtasks) };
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
            ParentKey = task.ParentKey,
            WaitingSince = FormatWaitingSince(task.WaitingSince)
        };
}
