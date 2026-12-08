using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Tests;

/// <summary>An <see cref="ITaskStore"/> in memory with the default flow, matching the TaskTracker migration seeds.</summary>
internal sealed class InMemoryTaskStore : ITaskStore
{
    private readonly List<Row> _rows = [];
    private readonly List<TaskComment> _comments = [];
    private readonly HashSet<(long Blocker, long Blocked)> _links = [];
    private readonly Dictionary<string, long> _counters = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _clock = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public List<TaskFlowStep> Steps { get; } =
    [
        new(TaskFlowSteps.Backlog, "Backlog", "", 10, TaskStepCategory.ToDo, false, true, "Backlog", TaskFlowSteps.Selected, TaskAutoAdvance.BlockersDone),
        new(TaskFlowSteps.ToDo, "To Do", "", 20, TaskStepCategory.ToDo, false, true, "To Do", TaskFlowSteps.Selected, TaskAutoAdvance.BlockersDone),
        new(TaskFlowSteps.Selected, "Selected for Development", "", 30, TaskStepCategory.ToDo, true, true, "Selected for Development", null, null),
        new(TaskFlowSteps.InProgress, "In Progress", "", 40, TaskStepCategory.InProgress, false, true, "In Progress", null, null),
        new(TaskFlowSteps.CodeReview, "Code Review", "", 50, TaskStepCategory.InProgress, false, true, "Code Review", null, null),
        new(TaskFlowSteps.InReview, "In Review", "", 60, TaskStepCategory.InProgress, false, true, "In Review", TaskFlowSteps.Done, TaskAutoAdvance.PullRequestsMerged),
        new(TaskFlowSteps.Done, "Done", "", 70, TaskStepCategory.Done, false, true, "Done", null, null)
    ];

    public List<TaskFlag> Flags { get; } = [];
    public List<(string Key, string Step)> Moves { get; } = [];

    private sealed class Row
    {
        public required WorkTask Task;
        public HashSet<string> Flags = new(StringComparer.Ordinal);
        public long? ParentId;
    }

    public WorkTask Add(string key, string step = TaskFlowSteps.Selected, params string[] flags)
    {
        var project = TaskKeys.ProjectOf(key);
        var number = long.Parse(key[(key.LastIndexOf('-') + 1)..]);
        _counters[project] = Math.Max(_counters.GetValueOrDefault(project), number);
        var row = new Row
        {
            Task = new WorkTask(_rows.Count + 1, key, project, "s", "d", step, TaskIssueTypes.Task, null, 0, null, null, null, Tick(), Tick())
        };
        row.Flags.UnionWith(flags);
        _rows.Add(row);
        return Materialize(row);
    }

    public IReadOnlyList<TaskFlowStep> GetSteps() => Steps.OrderBy(step => step.SortOrder).ToList();
    public IReadOnlyList<TaskFlag> GetFlags() => Flags.ToList();

    public IReadOnlyList<WorkTask> Search(TaskQuery query)
    {
        var categories = Steps.ToDictionary(step => step.Key, step => step.Category);
        var result = _rows.Select(Materialize).Where(task =>
            query.ProjectKeys.Contains(task.ProjectKey, StringComparer.OrdinalIgnoreCase) &&
            (query.Steps.Count == 0 || query.Steps.Contains(task.StepKey)) &&
            (query.Categories.Count == 0 || query.Categories.Contains(categories.GetValueOrDefault(task.StepKey))) &&
            (query.ExcludedCategories.Count == 0 || !query.ExcludedCategories.Contains(categories.GetValueOrDefault(task.StepKey))) &&
            (!query.ExcludeEpics || task.IssueType != TaskIssueTypes.Epic) &&
            query.RequiredFlags.All(flag => task.Flags.Contains(flag)) &&
            !query.ExcludedFlags.Any(flag => task.Flags.Contains(flag)));
        result = query.Order switch
        {
            TaskOrder.PriorityThenCreated => result.OrderByDescending(task => task.Priority).ThenBy(task => task.Created).ThenBy(task => task.Id),
            TaskOrder.UpdatedAscending => result.OrderBy(task => task.Updated).ThenBy(task => task.Id),
            TaskOrder.UpdatedDescending => result.OrderByDescending(task => task.Updated).ThenBy(task => task.Key),
            _ => result.OrderBy(task => task.Created).ThenBy(task => task.Id)
        };
        return (query.Limit is { } limit ? result.Take(limit) : result).ToList();
    }

    public WorkTask? Find(string key) => RowOf(key) is { } row ? Materialize(row) : null;
    public WorkTask? FindById(long id) => _rows.FirstOrDefault(row => row.Task.Id == id) is { } row ? Materialize(row) : null;

    public WorkTask? FindByCorrelation(string projectKey, string correlationId) =>
        _rows.Select(Materialize).FirstOrDefault(task =>
            string.Equals(task.ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase) && task.CorrelationId == correlationId);

    public WorkTask Create(NewWorkTask task)
    {
        var project = task.ProjectKey.ToUpperInvariant();
        var number = _counters[project] = _counters.GetValueOrDefault(project) + 1;
        var parent = task.ParentKey is null ? null : RowOf(task.ParentKey) ?? throw new KeyNotFoundException(task.ParentKey);
        var step = task.StepKey is null ? Steps.First(candidate => candidate.IsInitial).Key : Resolve(task.StepKey);
        var row = new Row
        {
            Task = new WorkTask(_rows.Count + 1, $"{project}-{number}", project, task.Title, task.Description, step,
                task.IssueType, null, task.Priority, task.CorrelationId, null, null, Tick(), Tick()),
            ParentId = parent?.Task.Id
        };
        _rows.Add(row);
        return Materialize(row);
    }

    public bool Update(string key, string title, string description)
    {
        if (RowOf(key) is not { } row) return false;
        row.Task = row.Task with { Title = title, Description = description, Updated = Tick() };
        return true;
    }

    public bool Delete(string key) => RowOf(key) is { } row && _rows.Remove(row);

    public string MoveTo(string key, string step)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        var stepKey = Resolve(step);
        row.Task = row.Task with { StepKey = stepKey, Updated = Tick() };
        Moves.Add((key, stepKey));
        return stepKey;
    }

    public bool AddFlag(string key, string flag)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        var added = row.Flags.Add(flag);
        if (added) Touch(row);
        return added;
    }

    public bool RemoveFlag(string key, string flag)
    {
        if (RowOf(key) is not { } row || !row.Flags.Remove(flag)) return false;
        Touch(row);
        return true;
    }

    public int ClearFlags(string key)
    {
        if (RowOf(key) is not { } row) return 0;
        var count = row.Flags.Count;
        row.Flags.Clear();
        if (count > 0) Touch(row);
        return count;
    }

    public void AddComment(string key, string author, string body)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        _comments.Add(new TaskComment(_comments.Count + 1, row.Task.Id, author, body, Tick(), false));
        Touch(row);
    }

    public IReadOnlyList<TaskComment> GetComments(string key, int? latest = null)
    {
        var id = RowOf(key)?.Task.Id;
        var comments = _comments.Where(comment => comment.TaskId == id);
        return (latest is { } count ? comments.Reverse().Take(count) : comments).ToList();
    }

    public void Link(string blockerKey, string blockedKey) =>
        _links.Add(((RowOf(blockerKey) ?? throw new KeyNotFoundException(blockerKey)).Task.Id,
            (RowOf(blockedKey) ?? throw new KeyNotFoundException(blockedKey)).Task.Id));

    public IReadOnlyList<TaskComment> GetUnsyncedComments(long taskId) =>
        _comments.Where(comment => comment.TaskId == taskId && !comment.JiraSynced).ToList();

    public IReadOnlySet<long> TasksWithUnsyncedComments(IReadOnlyCollection<string> projectKeys) =>
        _comments.Where(comment => !comment.JiraSynced).Select(comment => comment.TaskId).ToHashSet();

    public void MarkCommentSynced(long commentId)
    {
        var index = _comments.FindIndex(comment => comment.Id == commentId);
        _comments[index] = _comments[index] with { JiraSynced = true };
    }

    public bool SetJiraKey(long taskId, string jiraKey)
    {
        var row = _rows.First(candidate => candidate.Task.Id == taskId);
        if (row.Task.JiraKey is not null) return false;
        row.Task = row.Task with { JiraKey = jiraKey };
        return true;
    }

    public void SetJiraSyncedHash(long taskId, string hash)
    {
        var row = _rows.First(candidate => candidate.Task.Id == taskId);
        row.Task = row.Task with { JiraSyncedHash = hash };
    }

    public void SaveStep(TaskFlowStep step)
    {
        Steps.RemoveAll(existing => existing.Key == step.Key);
        Steps.Add(step);
    }

    public bool DeleteStep(string key) => Steps.RemoveAll(step => step.Key == key && !step.IsSystem) > 0;

    public void SaveFlag(TaskFlag flag)
    {
        Flags.RemoveAll(existing => existing.Key == flag.Key);
        Flags.Add(flag);
    }

    public bool DeleteFlag(string key) => Flags.RemoveAll(flag => flag.Key == key) > 0;

    public void SetSubtask(string key, string parentKey)
    {
        var row = RowOf(key)!;
        row.ParentId = RowOf(parentKey)!.Task.Id;
        row.Task = row.Task with { IssueType = TaskIssueTypes.SubTask };
    }

    private Row? RowOf(string key) =>
        _rows.FirstOrDefault(row => string.Equals(row.Task.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    private string Resolve(string step) =>
        (Steps.FirstOrDefault(candidate => string.Equals(candidate.Key, step, StringComparison.OrdinalIgnoreCase)) ??
         Steps.FirstOrDefault(candidate => string.Equals(candidate.Name, step, StringComparison.OrdinalIgnoreCase)))?.Key
        ?? throw new InvalidOperationException($"Flow step '{step}' does not exist.");

    private void Touch(Row row) => row.Task = row.Task with { Updated = Tick() };

    private DateTime Tick() => _clock = _clock.AddSeconds(1);

    private WorkTask Materialize(Row row) => row.Task with
    {
        ParentKey = row.ParentId is { } parentId ? _rows.First(parent => parent.Task.Id == parentId).Task.Key : null,
        Flags = row.Flags.OrderBy(flag => flag, StringComparer.Ordinal).ToList(),
        Blockers = _links.Where(link => link.Blocked == row.Task.Id)
            .Select(link => _rows.First(blocker => blocker.Task.Id == link.Blocker).Task)
            .Select(blocker => new TaskBlocker(blocker.Key, blocker.StepKey)).OrderBy(blocker => blocker.Key).ToList()
    };
}

internal static class ListExtensions
{
    public static T AddReturn<T>(this List<T> list, T item) { list.Add(item); return item; }
}

internal sealed class FakePullRequests : IAgentPullRequestRepository
{
    public List<AgentPullRequestRecord> Records { get; } = [];

    /// <summary>State by pull request URL; rows without an entry are Open.</summary>
    public Dictionary<string, PullRequestState> States { get; } = [];

    /// <summary>Every <see cref="MarkState"/> call, by row id (the 1-based index into <see cref="Records"/>).</summary>
    public List<(long Id, PullRequestState State)> Marks { get; } = [];

    public void Record(AgentPullRequestRecord pr) => Records.Add(pr);
    public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) => Records.Where(r => r.AgentId == agentId).ToList();
    public IReadOnlyList<AgentPullRequestRecord> GetAll() => Records.ToList();

    public IReadOnlyList<StoredAgentPullRequest> GetAllStored() =>
        Records.Select((pr, index) => new StoredAgentPullRequest(
            index + 1, pr, States.GetValueOrDefault(pr.PullRequestUrl, PullRequestState.Open))).ToList();

    public void MarkState(long id, PullRequestState state)
    {
        Marks.Add((id, state));
        States[Records[(int)id - 1].PullRequestUrl] = state;
    }
}

internal sealed class FakeMerge(HashSet<string> merged) : IPullRequestMergeChecker
{
    public Task<bool> IsMergedAsync(string token, AgentPullRequestRecord pr, CancellationToken ct) =>
        Task.FromResult(merged.Contains(pr.PullRequestUrl));
}
