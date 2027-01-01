using AiDashboard.Agents;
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

    /// <summary>True when the task's flow step is in the Done category.</summary>
    public bool Done { get; init; }
    public IReadOnlyList<string> FlagNames { get; init; } = [];
    public string? JiraKey { get; init; }
    public string? ParentKey { get; init; }

    /// <summary>Keys of the open blockers that were set by the queue (TaskLinkOrigins.Queue).</summary>
    public IReadOnlyList<string> QueuedBehind { get; init; } = [];

    /// <summary>UTC ISO 8601 time since which the task waits for a human, or null. For a mastertask: the oldest
    /// waiting subtask's value, falling back to its own.</summary>
    public string? WaitingSince { get; init; }

    /// <summary>True when the task (for a mastertask: any subtask) is stuck; see <see cref="StuckContext"/>.</summary>
    public bool Stuck { get; init; }

    /// <summary>UTC ISO 8601 time since which the task is stuck, or null. For a mastertask: the oldest stuck subtask's value.</summary>
    public string? StuckSince { get; init; }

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

    /// <summary>True when the subtask is stuck; see <see cref="StuckContext"/>.</summary>
    public bool Stuck { get; init; }

    /// <summary>UTC ISO 8601 time since which the subtask is stuck, or null.</summary>
    public string? StuckSince { get; init; }
}

/// <summary>
/// Decides which tasks are stuck: not Backlog or Done, not waiting for a human (<c>WaitingSince</c> is set), not
/// claimed by a working agent (the task itself or its mastertask) and in the step for longer than the threshold
/// (<c>Dashboard.StuckTaskMinutes</c>, counted from <c>StepEnteredAt</c>, else <c>Updated</c>).
/// </summary>
public sealed class StuckContext(
    IReadOnlySet<string> claimedKeys, DateTime now, TimeSpan threshold, IReadOnlyList<TaskFlowStep> steps)
{
    // Same rule as the client's isStale (STALE_AFTER_POLLS * POLL_INTERVAL_MS).
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(90);
    private static readonly string[] WorkCapabilities = ["planning", "builder", "review"];

    public static StuckContext Create(
        IntegrationSettings settings, IEnumerable<AgentView> agents, DateTime now, IReadOnlyList<TaskFlowStep> steps) =>
        new(ClaimedKeys(agents, now), now, TimeSpan.FromMinutes(settings.Dashboard.StuckTaskMinutes), steps);

    /// <summary>Lower-cased issue keys of enabled, online, running agents (same signal as the client's workingIssueKeys).</summary>
    public static HashSet<string> ClaimedKeys(IEnumerable<AgentView> agents, DateTime now)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in agents)
        {
            if (agent.Status is not { } status || !agent.Enabled || status.State != "Running" ||
                string.IsNullOrEmpty(status.CurrentIssueKey) || status.HeartbeatAt is not { } heartbeat ||
                now - DateTime.SpecifyKind(heartbeat, DateTimeKind.Utc) > HeartbeatTimeout)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(status.CurrentCapability) &&
                !WorkCapabilities.Contains(status.CurrentCapability.ToLowerInvariant()))
            {
                continue;
            }

            keys.Add(status.CurrentIssueKey);
        }

        return keys;
    }

    /// <summary>The time the task has been stuck since, or null when it is not stuck by its own state.</summary>
    public DateTime? OwnSince(WorkTask task)
    {
        var category = steps.FirstOrDefault(step => step.Key == task.StepKey)?.Category;
        if (task.StepKey == TaskFlowSteps.Backlog || category is null or TaskStepCategory.Done ||
            task.WaitingSince is not null || claimedKeys.Contains(task.Key) ||
            (task.ParentKey is { } parent && claimedKeys.Contains(parent)))
        {
            return null;
        }

        var since = task.StepEnteredAt ?? task.Updated;
        return now - since > threshold ? since : null;
    }

    /// <summary>For a task with subtasks the oldest stuck subtask's time; otherwise <see cref="OwnSince"/>.</summary>
    public DateTime? Since(WorkTask task, IReadOnlyCollection<WorkTask> subtasks)
    {
        if (subtasks.Count == 0)
        {
            return OwnSince(task);
        }

        var stuck = subtasks.Select(OwnSince).Where(since => since is not null).ToList();
        return stuck.Count == 0 ? null : stuck.Min();
    }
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
    ITaskStore store, IntegrationSettings settings, Func<IReadOnlyList<string>> projectKeys,
    Func<IReadOnlyList<AgentView>>? agents = null, TimeProvider? clock = null) : IActiveAiTaskService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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
        var stuck = Stuck(steps);
        var children = SubtasksOf(tasks, keys, steps, stuck);
        var ordered = tasks.Select(task => WithSubtasks(Map(task, steps, flags, stuck), children)).ToList();
        ordered.Sort(CompareByKey);
        return Task.FromResult<IReadOnlyList<ActiveAiTask>>(ordered);
    }

    public Task<int> CountActiveAsync(
        CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null) =>
        Task.FromResult(Query(ProjectKeys(excludedProjects), null).Count);

    private StuckContext Stuck(IReadOnlyList<TaskFlowStep> steps) =>
        StuckContext.Create(settings, agents?.Invoke() ?? [], _clock.GetUtcNow().UtcDateTime, steps);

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
        var stuck = Stuck(steps);
        var children = SubtasksOf([task], projectKeys(), steps, stuck);
        return Task.FromResult<ActiveAiTask?>(WithSubtasks(Map(task, steps, FlagNames(), stuck), children));
    }

    // Subtasks come from the store (not the visible cards), so Done subtasks count too. Only in-scope projects.
    private ILookup<string, ActiveAiSubtask> SubtasksOf(
        IReadOnlyList<WorkTask> parents, IReadOnlyList<string> scope, IReadOnlyList<TaskFlowStep> steps,
        StuckContext? stuck)
    {
        if (parents.Count == 0 || scope.Count == 0)
        {
            return Array.Empty<WorkTask>().ToLookup(t => string.Empty, t => ToSubtask(t, steps, stuck));
        }

        var parentKeys = parents.Select(parent => parent.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return store.Search(new TaskQuery(scope))
            .Where(child => child.IsSubTask && child.ParentKey is { } parent && parentKeys.Contains(parent))
            .OrderBy(child => child.Key, Comparer<string>.Create((a, b) => CompareKeys(a, b)))
            .ToLookup(child => child.ParentKey!, child => ToSubtask(child, steps, stuck), StringComparer.OrdinalIgnoreCase);
    }

    internal static int CompareKeys(string left, string right)
    {
        var leftNumber = NumberOf(left);
        var rightNumber = NumberOf(right);
        return leftNumber is { } l && rightNumber is { } r && l != r
            ? l.CompareTo(r)
            : string.CompareOrdinal(left, right);
    }

    internal static ActiveAiSubtask ToSubtask(
        WorkTask task, IReadOnlyList<TaskFlowStep> steps, StuckContext? stuck = null)
    {
        var stuckSince = stuck?.OwnSince(task);
        var step = steps.FirstOrDefault(s => s.Key == task.StepKey);
        return new ActiveAiSubtask(task.Key, task.Title, step?.Name ?? task.StepKey, task.StepKey,
            step?.Category == TaskStepCategory.Done, task.Flags.ToList())
            { Category = step?.Category, WaitingSince = FormatWaitingSince(task.WaitingSince),
              Stuck = stuckSince is not null, StuckSince = FormatWaitingSince(stuckSince) };
    }

    /// <summary>Formats a stored timestamp (UTC) as an ISO 8601 string with a Z suffix; null stays null.</summary>
    public static string? FormatWaitingSince(DateTime? value) => value is { } time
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
                Stuck = subtasks.Any(s => s.Stuck),
                StuckSince = subtasks.Where(s => s.StuckSince is not null).Select(s => s.StuckSince)
                    .Min(StringComparer.Ordinal),
                Subtasks = subtasks, SubtaskTotal = subtasks.Count, SubtaskDone = subtasks.Count(s => s.Done),
                SubtaskPercent = SubtaskProgress.Calculate(subtasks) };
    }

    private Dictionary<string, string> FlagNames() =>
        store.GetFlags().ToDictionary(flag => flag.Key, flag => flag.Name, StringComparer.Ordinal);

    /// <summary>An open blocker is not in the Done category; without a category it is open unless its step is Done.</summary>
    internal static IReadOnlyList<string> OpenBlockerKeys(WorkTask task, string origin) =>
        task.Blockers
            .Where(blocker => blocker.Origin == origin &&
                (blocker.Category is { } category
                    ? category != TaskStepCategory.Done
                    : blocker.StepKey != "Done"))
            .Select(blocker => blocker.Key).ToList();

    internal static ActiveAiTask Map(
        WorkTask task, IReadOnlyList<TaskFlowStep> steps, IReadOnlyDictionary<string, string> flagNames,
        StuckContext? stuck = null) =>
        new(task.Key, task.Title,
            steps.FirstOrDefault(step => step.Key == task.StepKey)?.Name ?? task.StepKey,
            task.Description, task.Flags)
        {
            StatusKey = task.StepKey,
            Done = steps.FirstOrDefault(step => step.Key == task.StepKey)?.Category == TaskStepCategory.Done,
            FlagNames = task.Flags.Select(flag => flagNames.GetValueOrDefault(flag, flag)).ToList(),
            JiraKey = task.JiraKey,
            ParentKey = task.ParentKey,
            QueuedBehind = OpenBlockerKeys(task, TaskLinkOrigins.Queue),
            WaitingSince = FormatWaitingSince(task.WaitingSince),
            Stuck = stuck?.OwnSince(task) is not null,
            StuckSince = FormatWaitingSince(stuck?.OwnSince(task))
        };
}
