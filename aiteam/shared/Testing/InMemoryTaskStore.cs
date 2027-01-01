namespace AiTeam.Tasks.Testing;

/// <summary>An <see cref="ITaskStore"/> in memory with the default flow, matching the TaskTracker migration seeds.</summary>
public sealed class InMemoryTaskStore : ITaskStore
{
    private readonly List<Row> _rows = [];
    private readonly List<TaskComment> _comments = [];
    private readonly Dictionary<(long Blocker, long Blocked), string> _links = [];
    private readonly Dictionary<string, long> _counters = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _clock = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly object _sparringLock = new();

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
        public HashSet<string> BlockerManagedFlags = new(StringComparer.Ordinal);
        public long? ParentId;
    }

    public WorkTask Add(string key, string step = TaskFlowSteps.Selected, params string[] flags)
    {
        var project = TaskKeys.ProjectOf(key);
        var number = long.Parse(key[(key.LastIndexOf('-') + 1)..]);
        _counters[project] = Math.Max(_counters.GetValueOrDefault(project), number);
        var created = Tick();
        var updated = Tick();
        var row = new Row
        {
            Task = new WorkTask(
                _rows.Count + 1, key, project, "s", "d", step, TaskIssueTypes.Task, null, 0, null, null, null, created, updated)
            {
                JiraLabelsSynced = true,
                StepEnteredAt = updated,
                CompletedAt = Steps.FirstOrDefault(candidate => candidate.Key == step)?.Category == TaskStepCategory.Done
                    ? updated
                    : null
            }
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
            (!query.RequireJiraLabelsSynced || task.JiraLabelsSynced) &&
            !query.ExcludedFlags.Any(flag => task.Flags.Contains(flag)));
        result = query.Order switch
        {
            TaskOrder.PriorityThenCreated => result.OrderByDescending(task => task.Priority).ThenBy(task => task.Created).ThenBy(task => task.Id),
            TaskOrder.UpdatedAscending => result.OrderBy(task => task.Updated).ThenBy(task => task.Id),
            TaskOrder.UpdatedDescending => result.OrderByDescending(task => task.Updated).ThenBy(task => task.Key),
            TaskOrder.CompletedDescending => result.OrderByDescending(task => task.CompletedAt ?? DateTime.MinValue).ThenBy(task => task.Key),
            _ => result.OrderBy(task => task.Created).ThenBy(task => task.Id)
        };
        return (query.Limit is { } limit ? result.Take(limit) : result).ToList();
    }

    public WorkTask? Find(string key) => RowOf(key) is { } row ? Materialize(row) : null;
    public WorkTask? FindById(long id) => _rows.FirstOrDefault(row => row.Task.Id == id) is { } row ? Materialize(row) : null;

    public WorkTask? FindByCorrelation(string projectKey, string correlationId) =>
        _rows.Select(Materialize).FirstOrDefault(task =>
            string.Equals(task.ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase) && task.CorrelationId == correlationId);

    public WorkTask Create(NewWorkTask task) => CreateCore(task, null);

    public WorkTask CreateLinkedToJira(NewWorkTask task, string jiraKey)
    {
        if (string.IsNullOrWhiteSpace(jiraKey))
        {
            throw new InvalidOperationException("A Jira key is required to link a task.");
        }

        return CreateCore(task, jiraKey.Trim());
    }

    private WorkTask CreateCore(NewWorkTask task, string? jiraKey)
    {
        var project = task.ProjectKey.ToUpperInvariant();
        var number = _counters[project] = _counters.GetValueOrDefault(project) + 1;
        var parent = task.ParentKey is null ? null : RowOf(task.ParentKey) ?? throw new KeyNotFoundException(task.ParentKey);
        var step = task.StepKey is null ? Steps.First(candidate => candidate.IsInitial).Key : Resolve(task.StepKey);
        // New tasks never start in ToDo: the Jira workflow has no 'To Do' status, so they go to Backlog.
        if (string.Equals(step, TaskFlowSteps.ToDo, StringComparison.OrdinalIgnoreCase))
        {
            step = TaskFlowSteps.Backlog;
        }

        var created = Tick();
        var updated = Tick();
        var row = new Row
        {
            Task = new WorkTask(
                _rows.Count + 1, $"{project}-{number}", project, task.Title, task.Description, step,
                task.IssueType, null, task.Priority, task.CorrelationId, jiraKey, null, created, updated)
            {
                JiraLabelsSynced = jiraKey is null,
                StepEnteredAt = updated,
                CompletedAt = Steps.FirstOrDefault(candidate => candidate.Key == step)?.Category == TaskStepCategory.Done
                    ? updated
                    : null
            },
            ParentId = parent?.Task.Id
        };
        if (jiraKey is not null)
        {
            var jiraStatus = Steps.FirstOrDefault(candidate => candidate.Key == step)?.JiraStatus;
            row.Task = row.Task with { JiraSyncedHash = TaskMirrorHash.Compute(row.Task, jiraStatus) };
        }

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
        var wasDone = Steps.FirstOrDefault(candidate => candidate.Key == row.Task.StepKey)?.Category == TaskStepCategory.Done;
        var isDone = Steps.FirstOrDefault(candidate => candidate.Key == stepKey)?.Category == TaskStepCategory.Done;
        var updated = Tick();
        row.Task = row.Task with
        {
            StepKey = stepKey,
            Updated = updated,
            StepEnteredAt = row.Task.StepKey != stepKey || row.Task.StepEnteredAt is null ? updated : row.Task.StepEnteredAt,
            CompletedAt = !isDone ? null : wasDone ? row.Task.CompletedAt : updated
        };
        Moves.Add((key, stepKey));
        return stepKey;
    }

    public bool AddFlag(string key, string flag)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        row.BlockerManagedFlags.Remove(flag);
        var added = row.Flags.Add(flag);
        if (added) Touch(row);
        return added;
    }

    public long? AddSparringComment(string key, string author, string body, long? replyToId = null)
    {
        lock (_sparringLock)
        {
            var row = RowOf(key) ?? throw new KeyNotFoundException(key);
            if (!row.Flags.Contains(SparringFlags.Sparring) || row.Flags.Contains(SparringFlags.Approved)) return null;
            var id = AddComment(key, author, body, TaskCommentAuthor.User, replyToId);
            AddFlag(key, SparringFlags.TechDiscussion);
            RemoveFlag(key, SparringFlags.Ready);
            return id;
        }
    }

    public bool ApproveSparringPlan(string key, string author, string body)
    {
        lock (_sparringLock)
        {
            var row = RowOf(key) ?? throw new KeyNotFoundException(key);
            if (!row.Flags.Contains(SparringFlags.Sparring) || row.Flags.Contains(SparringFlags.Approved) ||
                !row.Flags.Contains(SparringFlags.Ready) || row.Flags.Contains(SparringFlags.TechDiscussion)) return false;
            AddFlag(key, SparringFlags.Approved);
            MoveTo(key, TaskFlowSteps.Selected);
            AddComment(key, author, body, TaskCommentAuthor.System);
            return true;
        }
    }

    public bool RemoveFlag(string key, string flag)
    {
        if (RowOf(key) is not { } row || !row.Flags.Remove(flag)) return false;
        row.BlockerManagedFlags.Remove(flag);
        Touch(row);
        return true;
    }

    public bool AddBlockerFlag(string key, string flag)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        if (!row.Flags.Add(flag)) return false;
        row.BlockerManagedFlags.Add(flag);
        Touch(row);
        return true;
    }

    public bool RemoveBlockerFlag(string key, string flag)
    {
        if (RowOf(key) is not { } row || !row.BlockerManagedFlags.Contains(flag)) return false;
        return RemoveFlag(key, flag);
    }

    public int ClearFlags(string key)
    {
        if (RowOf(key) is not { } row) return 0;
        var count = row.Flags.Count;
        row.Flags.Clear();
        row.BlockerManagedFlags.Clear();
        if (count > 0) Touch(row);
        return count;
    }

    public long AddComment(
        string key, string author, string body, TaskCommentAuthor authorType = TaskCommentAuthor.Agent,
        long? replyToId = null)
    {
        var row = RowOf(key) ?? throw new KeyNotFoundException(key);
        var id = _comments.Count + 1;
        var replyTo = _comments.Any(c => c.Id == replyToId && c.TaskId == row.Task.Id) ? replyToId : null;
        _comments.Add(new TaskComment(id, row.Task.Id, author, body, Tick(), false)
        {
            AuthorType = authorType,
            ReplyToId = replyTo
        });
        Touch(row);
        return id;
    }

    public IReadOnlyList<TaskComment> GetComments(string key, int? latest = null)
    {
        var id = RowOf(key)?.Task.Id;
        var comments = _comments.Where(comment => comment.TaskId == id);
        return (latest is { } count ? comments.Reverse().Take(count) : comments).ToList();
    }

    public bool Link(string blockerKey, string blockedKey, string origin = TaskLinkOrigins.Manual)
    {
        if (!TaskLinkOrigins.IsValid(origin))
        {
            throw new ArgumentException($"Unknown link origin '{origin}'.", nameof(origin));
        }

        var blocker = (RowOf(blockerKey) ?? throw new KeyNotFoundException(blockerKey)).Task.Id;
        var blocked = (RowOf(blockedKey) ?? throw new KeyNotFoundException(blockedKey)).Task.Id;
        if (blocker == blocked)
        {
            return false;
        }

        var seen = new HashSet<long> { blocker };
        var pending = new Stack<long>([blocker]);
        while (pending.TryPop(out var current))
        {
            foreach (var link in _links.Keys.Where(link => link.Blocked == current))
            {
                if (link.Blocker == blocked)
                {
                    return false;
                }

                if (seen.Add(link.Blocker))
                {
                    pending.Push(link.Blocker);
                }
            }
        }

        if (_links.TryAdd((blocker, blocked), origin) || origin != TaskLinkOrigins.Queue)
        {
            return true;
        }

        // The pair already existed; a queue link only counts if the existing link is queue-origin.
        return _links[(blocker, blocked)] == TaskLinkOrigins.Queue;
    }

    public IReadOnlyList<WorkTask> GetRunningTasks(string projectKey, string excludeKey)
    {
        var excluded = new HashSet<long>();
        var self = RowOf(excludeKey);
        if (self is not null)
        {
            excluded.Add(self.Task.Id);
            for (var parent = self.ParentId; parent is { } parentId && excluded.Add(parentId);)
            {
                parent = _rows.FirstOrDefault(row => row.Task.Id == parentId)?.ParentId;
            }

            var grew = true;
            while (grew)
            {
                grew = false;
                foreach (var row in _rows.Where(row => row.ParentId is { } p && excluded.Contains(p)))
                {
                    grew |= excluded.Add(row.Task.Id);
                }
            }
        }

        string[] idle = ["backlog", "todo", "to do"];
        return _rows
            .Where(row => string.Equals(row.Task.ProjectKey, projectKey.Trim(), StringComparison.OrdinalIgnoreCase)
                && !excluded.Contains(row.Task.Id))
            .Where(row =>
            {
                var step = Steps.FirstOrDefault(candidate => candidate.Key == row.Task.StepKey);
                return step is null
                    ? !idle.Contains(row.Task.StepKey.ToLowerInvariant())
                    : step.Category != TaskStepCategory.Done
                        && !idle.Contains(step.Key.ToLowerInvariant()) && !idle.Contains(step.Name.ToLowerInvariant());
            })
            .OrderBy(row => row.Task.Key, StringComparer.Ordinal)
            .Select(Materialize).ToList();
    }

    public IReadOnlyList<string> RemoveQueueLinks(string blockedKey)
    {
        var id = RowOf(blockedKey)?.Task.Id;
        var removed = _links.Where(link => link.Key.Blocked == id && link.Value == TaskLinkOrigins.Queue)
            .Select(link => link.Key).ToList();
        foreach (var link in removed)
        {
            _links.Remove(link);
        }

        return removed.Select(link => _rows.First(row => row.Task.Id == link.Blocker).Task.Key)
            .OrderBy(key => key, StringComparer.Ordinal).ToList();
    }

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

    public bool SetJiraKeyPendingLabelSync(long taskId, string jiraKey, string? jiraSyncedHash)
    {
        var row = _rows.FirstOrDefault(candidate => candidate.Task.Id == taskId);
        if (row is null || row.Task.JiraKey is not null) return false;
        row.Task = row.Task with
        {
            JiraKey = jiraKey,
            JiraSyncedHash = jiraSyncedHash,
            JiraLabelsSynced = false
        };
        return true;
    }

    public void SetJiraSyncedHash(long taskId, string hash)
    {
        var row = _rows.First(candidate => candidate.Task.Id == taskId);
        if (row.Task.JiraLabelsSynced)
        {
            row.Task = row.Task with { JiraSyncedHash = hash };
        }
    }

    public void ReconcileJiraFlagsAndSync(
        WorkTask expectedTask, IReadOnlyCollection<string> labels, string? jiraSyncedHash)
    {
        var flags = labels.Select(label => label.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (flags.Any(flag => !TaskKeys.IsValidFlagKey(flag)))
        {
            throw new InvalidOperationException("Jira labels must be valid task flag keys before they can be imported.");
        }

        var row = _rows.FirstOrDefault(candidate => candidate.Task.Id == expectedTask.Id)
            ?? throw new KeyNotFoundException($"Task {expectedTask.Id} does not exist.");
        var current = Materialize(row);
        if (current.JiraLabelsSynced || current.JiraKey != expectedTask.JiraKey ||
            current.JiraSyncedHash != expectedTask.JiraSyncedHash || current.Title != expectedTask.Title ||
            current.Description != expectedTask.Description || current.StepKey != expectedTask.StepKey ||
            current.Updated != expectedTask.Updated || !current.Flags.SequenceEqual(expectedTask.Flags))
        {
            return;
        }

        row.Flags.UnionWith(flags);
        row.BlockerManagedFlags.ExceptWith(flags);
        foreach (var flag in flags.Where(flag => Flags.All(existing => existing.Key != flag)))
        {
            Flags.Add(new TaskFlag(flag, flag, "", false));
        }
        row.Task = row.Task with { JiraSyncedHash = jiraSyncedHash, JiraLabelsSynced = true };
    }

    public void MarkJiraLabelsPending(long taskId)
    {
        var row = _rows.FirstOrDefault(candidate => candidate.Task.Id == taskId)
            ?? throw new KeyNotFoundException($"Task {taskId} does not exist.");
        row.Task = row.Task with { JiraLabelsSynced = false };
    }

    public void SaveStep(TaskFlowStep step)
    {
        Steps.RemoveAll(existing => existing.Key == step.Key);
        Steps.Add(step);
    }

    public bool DeleteStep(string key) =>
        _rows.All(row => row.Task.StepKey != key) && Steps.RemoveAll(step => step.Key == key && !step.IsSystem) > 0;

    public void SaveFlag(TaskFlag flag)
    {
        Flags.RemoveAll(existing => existing.Key == flag.Key);
        Flags.Add(flag);
    }

    public bool DeleteFlag(string key) =>
        _rows.All(row => !row.Flags.Contains(key)) && Flags.RemoveAll(flag => flag.Key == key && !flag.IsSystem) > 0;

    public void SetSubtask(string key, string parentKey)
    {
        var row = RowOf(key)!;
        row.ParentId = RowOf(parentKey)!.Task.Id;
        row.Task = row.Task with { IssueType = TaskIssueTypes.SubTask };
    }

    public void SetWaitingSince(string key, DateTime? waitingSince)
    {
        var row = RowOf(key)!;
        row.Task = row.Task with { WaitingSince = waitingSince };
    }

    private Row? RowOf(string key) =>
        _rows.FirstOrDefault(row => string.Equals(row.Task.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    private string Resolve(string step) =>
        ResolveTrimmed(step.Trim());

    private string ResolveTrimmed(string step) =>
        (Steps.FirstOrDefault(candidate => string.Equals(candidate.Key, step, StringComparison.OrdinalIgnoreCase)) ??
         Steps.FirstOrDefault(candidate => string.Equals(candidate.Name, step, StringComparison.OrdinalIgnoreCase)))?.Key
        ?? throw new InvalidOperationException($"Flow step '{step}' does not exist.");

    private void Touch(Row row) => row.Task = row.Task with { Updated = Tick() };

    private DateTime Tick() => _clock = _clock.AddSeconds(1);

    private WorkTask Materialize(Row row) => row.Task with
    {
        ParentKey = row.ParentId is { } parentId ? _rows.First(parent => parent.Task.Id == parentId).Task.Key : null,
        Flags = row.Flags.OrderBy(flag => flag, StringComparer.Ordinal).ToList(),
        BlockerManagedFlags = row.BlockerManagedFlags.OrderBy(flag => flag, StringComparer.Ordinal).ToList(),
        Blockers = _links.Where(link => link.Key.Blocked == row.Task.Id)
            .Select(link => (Task: _rows.First(blocker => blocker.Task.Id == link.Key.Blocker).Task, Origin: link.Value))
            .Select(link => new TaskBlocker(
                link.Task.Key, link.Task.StepKey,
                Steps.FirstOrDefault(step => step.Key == link.Task.StepKey)?.Category, link.Origin))
            .OrderBy(blocker => blocker.Key).ToList()
    };
}
