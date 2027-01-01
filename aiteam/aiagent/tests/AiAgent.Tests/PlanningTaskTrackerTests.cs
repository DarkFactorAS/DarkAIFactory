using AiAgent.Providers;
using AiTeam.Tasks;

namespace AiAgent.Tests;

public sealed class PlanningTaskTrackerTests
{
    private sealed class FakeStore : ITaskStore
    {
        public Dictionary<string, WorkTask> Tasks { get; } = [];
        public List<string> Calls { get; } = [];
        public List<NewWorkTask> Created { get; } = [];
        public WorkTask? Correlated { get; set; }
        private int next = 100;

        public IReadOnlyList<WorkTask> Search(TaskQuery query) => [.. Tasks.Values];
        public WorkTask? Find(string key) => Tasks.GetValueOrDefault(key);
        public (string ProjectKey, string CorrelationId)? ExpectedCorrelation { get; set; }
        public List<(string ProjectKey, string CorrelationId)> CorrelationLookups { get; } = [];
        public WorkTask? FindByCorrelation(string projectKey, string correlationId)
        {
            CorrelationLookups.Add((projectKey, correlationId));
            return ExpectedCorrelation == (projectKey, correlationId) ? Correlated : null;
        }
        public WorkTask Create(NewWorkTask task)
        {
            Created.Add(task);
            return Make("P-" + next++, task.Title);
        }
        public bool AddFlag(string key, string flag) { Calls.Add($"add {key} {flag}"); return true; }
        public bool RemoveFlag(string key, string flag) { Calls.Add($"remove {key} {flag}"); return true; }
        public long AddComment(string key, string author, string body, TaskCommentAuthor authorType = TaskCommentAuthor.Agent, long? replyToId = null)
        {
            Calls.Add($"comment {key} {body}");
            return 1;
        }
        public string MoveTo(string key, string step) { Calls.Add($"move {key} {step}"); return step; }
        public IReadOnlyList<TaskComment> GetComments(string key, int? latest = null) =>
            [new TaskComment(1, 1, "a", "hello", DateTime.UtcNow, false)];
        public bool Link(string blockerKey, string blockedKey, string origin = TaskLinkOrigins.Manual)
        {
            Calls.Add($"link {blockerKey} {blockedKey}");
            return true;
        }

        public IReadOnlyList<WorkTask> GetRunningTasks(string projectKey, string excludeKey) => [];
        public IReadOnlyList<string> RemoveQueueLinks(string blockedKey) => [];

        public static WorkTask Make(string key, string title, string type = TaskIssueTypes.Task, string? parent = null) =>
            new(1, key, "P", title, "desc", "Backlog", type, parent, 0, null, null, null, DateTime.UtcNow, DateTime.UtcNow)
            {
                Flags = ["f1"],
                Blockers = [new TaskBlocker("P-9", "Done", TaskStepCategory.Done)]
            };

        public IReadOnlyList<TaskFlowStep> GetSteps() => throw new NotSupportedException();
        public IReadOnlyList<TaskFlag> GetFlags() => throw new NotSupportedException();
        public WorkTask? FindById(long id) => throw new NotSupportedException();
        public WorkTask CreateLinkedToJira(NewWorkTask task, string jiraKey) => throw new NotSupportedException();
        public bool Update(string key, string title, string description) => throw new NotSupportedException();
        public bool Delete(string key) => throw new NotSupportedException();
        public bool AddBlockerFlag(string key, string flag) => throw new NotSupportedException();
        public bool RemoveBlockerFlag(string key, string flag) => throw new NotSupportedException();
        public int ClearFlags(string key) => throw new NotSupportedException();
        public long? AddSparringComment(string key, string author, string body, long? replyToId = null) => throw new NotSupportedException();
        public bool ApproveSparringPlan(string key, string author, string body) => throw new NotSupportedException();
        public IReadOnlyList<TaskComment> GetUnsyncedComments(long taskId) => throw new NotSupportedException();
        public IReadOnlySet<long> TasksWithUnsyncedComments(IReadOnlyCollection<string> projectKeys) => throw new NotSupportedException();
        public void MarkCommentSynced(long commentId) => throw new NotSupportedException();
        public bool SetJiraKey(long taskId, string jiraKey) => throw new NotSupportedException();
        public bool SetJiraKeyPendingLabelSync(long taskId, string jiraKey, string? jiraSyncedHash) => throw new NotSupportedException();
        public void SetJiraSyncedHash(long taskId, string hash) => throw new NotSupportedException();
        public void ReconcileJiraFlagsAndSync(WorkTask expectedTask, IReadOnlyCollection<string> labels, string? jiraSyncedHash) => throw new NotSupportedException();
        public void SaveStep(TaskFlowStep step) => throw new NotSupportedException();
        public bool DeleteStep(string key) => throw new NotSupportedException();
        public void SaveFlag(TaskFlag flag) => throw new NotSupportedException();
        public bool DeleteFlag(string key) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SearchAndGetMapTasksToIssues()
    {
        var store = new FakeStore();
        store.Tasks["P-1"] = FakeStore.Make("P-1", "Sub", TaskIssueTypes.SubTask, "P-0");
        store.Tasks["P-2"] = FakeStore.Make("P-2", "Top", parent: "P-0");
        var tracker = new PlanningTaskTracker(store);

        var found = await tracker.SearchAsync(TaskQuery.ForProject("P"), CancellationToken.None);
        Assert.Equal(2, found.Count);
        var sub = await tracker.GetIssueAsync("P-1", CancellationToken.None);
        Assert.True(sub.IsSubTask);
        Assert.Equal("P-0", sub.ParentKey);
        Assert.Equal(["f1"], sub.Labels);
        Assert.Equal("P-9", Assert.Single(sub.Blockers).Key);
        Assert.Null((await tracker.GetIssueAsync("P-2", CancellationToken.None)).ParentKey);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => tracker.GetIssueAsync("P-404", CancellationToken.None));
    }

    [Fact]
    public async Task ConversationCommentsLabelsAndTransitionsGoToTheStore()
    {
        var store = new FakeStore();
        var tracker = new PlanningTaskTracker(store);

        Assert.Single(await tracker.GetConversationAsync("P-1", CancellationToken.None));
        Assert.Equal(["hello"], await tracker.GetCommentsAsync("P-1", CancellationToken.None));
        await tracker.AddLabelAsync("P-1", "l", CancellationToken.None);
        await tracker.RemoveLabelAsync("P-1", "l", CancellationToken.None);
        await tracker.AddCommentAsync("P-1", "text", CancellationToken.None);
        await tracker.TransitionToAsync("P-1", "Selected", CancellationToken.None);
        await tracker.LinkIssuesAsync("P-1", "P-2", CancellationToken.None);

        Assert.Equal(
            ["add P-1 l", "remove P-1 l", "comment P-1 text", "move P-1 Selected", "link P-1 P-2"], store.Calls);
    }

    [Fact]
    public async Task CreatesSubtasksAndTasksInBacklog()
    {
        var store = new FakeStore();
        store.Tasks["P-1"] = FakeStore.Make("P-1", "Parent");
        var tracker = new PlanningTaskTracker(store);

        var sub = await tracker.CreateSubtaskAsync("P-1", "s", "d", CancellationToken.None, "corr");
        var task = await tracker.CreateTaskAsync("P", "t", "d", "corr2", CancellationToken.None);

        Assert.Equal("P-100", sub);
        Assert.Equal("P-101", task);
        Assert.Equal(TaskIssueTypes.SubTask, store.Created[0].IssueType);
        Assert.Equal("P-1", store.Created[0].ParentKey);
        Assert.Equal("corr", store.Created[0].CorrelationId);
        Assert.Equal("Backlog", store.Created[1].StepKey);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            tracker.CreateSubtaskAsync("P-404", "s", "d", CancellationToken.None));
    }

    [Fact]
    public async Task FindsTaskByCorrelationId()
    {
        var store = new FakeStore();
        var tracker = new PlanningTaskTracker(store);
        store.ExpectedCorrelation = ("P", "c");
        Assert.Null(await tracker.FindTaskByCorrelationIdAsync("P", "c", CancellationToken.None));
        store.Correlated = FakeStore.Make("P-7", "x");
        Assert.Equal("P-7", await tracker.FindTaskByCorrelationIdAsync("P", "c", CancellationToken.None));
        Assert.Null(await tracker.FindTaskByCorrelationIdAsync("c", "P", CancellationToken.None));
        Assert.Equal([("P", "c"), ("P", "c"), ("c", "P")], store.CorrelationLookups);
    }
}
