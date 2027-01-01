using AiDashboard.Agents;
using AiDashboard.Tasks;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class AgentTaskEndpointsTests
{
    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    private static string Prop(IResult result, string name)
    {
        var value = ((IValueHttpResult)result).Value!;
        return value.GetType().GetProperty(name)!.GetValue(value)?.ToString() ?? string.Empty;
    }

    internal static readonly IAgentDefinitionRepository Projects = new FakeProjects("DFAI", "P", "OTHER");

    internal sealed class FakeProjects(params string[] keys) : IAgentDefinitionRepository
    {
        public IReadOnlyList<string> ListProjectKeys() => keys;
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => ListProjectKeys().ToDictionary(k => k, k => k);
        public IReadOnlyList<AgentView> List() => [];
        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null) => [];
        public AgentView? Find(long id) => null;
        public bool NameExists(string name, long? excludeId) => false;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> k) => [];
        public IReadOnlyList<string> ListBuilderProjectKeys() => keys;
        public AgentView Create(AgentWrite agent) => throw new NotSupportedException();
        public AgentView? Update(long id, AgentWrite agent) => throw new NotSupportedException();
        public bool SetEnabled(long id, bool enabled) => false;
        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool SoftDelete(long id) => false;
    }

    [Fact]
    public void Create_gives_a_project_key_and_enters_the_flow_at_the_initial_step()
    {
        var store = new InMemoryTaskStore();

        var result = AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest(" other ", " Title ", " Body "));

        Assert.Equal(201, Status(result));
        Assert.Equal("OTHER-1", Prop(result, "key"));
        var task = store.Find("OTHER-1")!;
        Assert.Equal(TaskFlowSteps.Selected, task.StepKey);
        Assert.Equal("Title", task.Title);
        Assert.Equal("Body", task.Description);
    }

    [Fact]
    public void Create_sparring_starts_in_the_backlog_flagged_for_the_tech_lead()
    {
        var store = new InMemoryTaskStore();

        var result = AgentTaskEndpoints.Create(store, Projects,
            new AgentTaskRequest("P", "Pick a cache", "How should we cache the board?", "Selected", "sparring"));

        Assert.Equal(201, Status(result));
        var task = store.Find("P-1")!;
        // Never the triaged step, even when a step is given, so Planning only discusses it.
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
        Assert.Contains(SparringFlags.Sparring, task.Flags);
        Assert.Contains(SparringFlags.TechDiscussion, task.Flags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("task")]
    public void Create_task_mode_is_the_default_and_adds_no_flags(string? mode)
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(201, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", null, mode))));

        var task = store.Find("P-1")!;
        Assert.Equal(TaskFlowSteps.Selected, task.StepKey);
        Assert.Empty(task.Flags);
    }

    [Fact]
    public void Create_rejects_an_unknown_mode()
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", null, "chat"))));
        Assert.Null(store.Find("P-1"));
    }

    [Fact]
    public void Create_accepts_a_known_step_and_rejects_an_unknown_one()
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(201, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", "Backlog"))));
        Assert.Equal(TaskFlowSteps.Backlog, store.Find("P-1")!.StepKey);
        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", "Nope"))));
        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", "Nope", "sparring"))));
        Assert.Null(store.Find("P-2"));
    }

    [Theory]
    [InlineData("todo")]
    [InlineData("ToDo")]
    public void Create_with_the_todo_step_lands_in_the_backlog(string step)
    {
        var store = new InMemoryTaskStore();

        var result = AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d", step));

        Assert.Equal(201, Status(result));
        Assert.Equal(TaskFlowSteps.Backlog, Prop(result, "step"));
        Assert.Equal(TaskFlowSteps.Backlog, store.Find("P-1")!.StepKey);
    }

    [Fact]
    public void Create_without_a_step_lands_in_the_initial_step()
    {
        var store = new InMemoryTaskStore();

        var result = AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "t", "d"));

        Assert.Equal(201, Status(result));
        Assert.Equal(TaskFlowSteps.Selected, store.Find("P-1")!.StepKey);
    }

    [Theory]
    [InlineData(null, "t", "d")]
    [InlineData(" ", "t", "d")]
    [InlineData("NOPE", "t", "d")]
    [InlineData("P", "", "d")]
    [InlineData("P", "t", null)]
    [InlineData("P", "t", "  ")]
    public void Create_rejects_missing_fields_and_unknown_projects(string? project, string? title, string? description)
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest(project, title, description))));
        Assert.Empty(store.Search(new TaskQuery(["P", "NOPE"])));
    }

    [Fact]
    public void Create_rejects_null_body_and_oversized_values()
    {
        var store = new InMemoryTaskStore();
        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects, null)));
        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects,
            new AgentTaskRequest("P", new string('t', AgentTaskEndpoints.MaxTitleLength + 1), "d"))));
        Assert.Equal(400, Status(AgentTaskEndpoints.Create(store, Projects,
            new AgentTaskRequest("P", "t", new string('d', AgentTaskEndpoints.MaxDescriptionLength + 1)))));
    }

    [Fact]
    public void List_and_get_only_show_configured_projects_and_filter_by_step()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.Backlog);
        store.Add("P-2", TaskFlowSteps.Done);
        store.Add("ZZ-1", TaskFlowSteps.Backlog);

        Assert.Equal(200, Status(AgentTaskEndpoints.List(store, Projects)));
        var all = (IEnumerable<object>)((IValueHttpResult)AgentTaskEndpoints.List(store, Projects)).Value!;
        Assert.Equal(2, all.Count());
        var backlog = (IEnumerable<object>)((IValueHttpResult)AgentTaskEndpoints.List(store, Projects, "Backlog")).Value!;
        Assert.Single(backlog);

        Assert.Equal(200, Status(AgentTaskEndpoints.Get(store, Projects, "P-1")));
        Assert.Equal(404, Status(AgentTaskEndpoints.Get(store, Projects, "ZZ-1")));
        Assert.Equal(404, Status(AgentTaskEndpoints.Get(store, Projects, "P-9")));
    }

    [Fact]
    public void Get_includes_the_subtasks_of_the_task()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.InProgress);
        store.Add("P-2", TaskFlowSteps.Done);
        store.Add("P-3", TaskFlowSteps.Backlog);
        store.SetSubtask("P-2", "P-1");

        var parent = ((IValueHttpResult)AgentTaskEndpoints.Get(store, Projects, "P-1")).Value!;
        var subtasks = ((IEnumerable<ActiveAiSubtask>)parent.GetType().GetProperty("subtasks")!.GetValue(parent)!).ToList();
        var only = Assert.Single(subtasks);
        Assert.Equal("P-2", only.Key);
        Assert.True(only.Done);

        var other = ((IValueHttpResult)AgentTaskEndpoints.Get(store, Projects, "P-3")).Value!;
        Assert.Empty((IEnumerable<ActiveAiSubtask>)other.GetType().GetProperty("subtasks")!.GetValue(other)!);
    }

    private sealed class FakePullRequests(Exception? error = null) : ITaskPullRequestRepository
    {
        public IReadOnlyList<TaskPullRequestRow> ListForTask(string taskKey) => error is not null
            ? throw error
            : [new(3, "https://github.com/o/a/pull/3", "https://github.com/o/a", "Open", null, null),
               new(7, "https://github.com/o/b/pull/7", "https://github.com/o/b", "Merged", null, "main")];
    }

    private static List<TaskPullRequestDto> PullRequestsOf(IResult result)
    {
        var value = ((IValueHttpResult)result).Value!;
        return ((IEnumerable<TaskPullRequestDto>)value.GetType().GetProperty("pullRequests")!.GetValue(value)!).ToList();
    }

    [Fact]
    public void Get_returns_pull_requests_in_order()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.InProgress);

        var result = AgentTaskEndpoints.Get(store, Projects, "P-1", pullRequests: new FakePullRequests());

        Assert.Equal([3L, 7L], PullRequestsOf(result).Select(p => p.PrNumber));
        Assert.Equal(["o/a", "o/b"], PullRequestsOf(result).Select(p => p.RepositoryName));
    }

    [Fact]
    public void Get_without_a_pull_request_repository_returns_an_empty_array()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.InProgress);

        Assert.Empty(PullRequestsOf(AgentTaskEndpoints.Get(store, Projects, "P-1")));
    }

    [Fact]
    public void Get_survives_a_failing_pull_request_repository()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.InProgress);

        var result = AgentTaskEndpoints.Get(store, Projects, "P-1", pullRequests: new FakePullRequests(new InvalidOperationException()));

        Assert.Equal(200, Status(result));
        Assert.Empty(PullRequestsOf(result));
    }

    [Fact]
    public void Edit_changes_title_and_description()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1", TaskFlowSteps.InProgress);

        Assert.Equal(200, Status(AgentTaskEndpoints.Edit(store, Projects, "P-1", new AgentTaskEditRequest(" New ", " Text "))));
        Assert.Equal("New", store.Find("P-1")!.Title);
        Assert.Equal(404, Status(AgentTaskEndpoints.Edit(store, Projects, "P-2", new AgentTaskEditRequest("a", "b"))));
        Assert.Equal(400, Status(AgentTaskEndpoints.Edit(store, Projects, "P-1", new AgentTaskEditRequest("", "b"))));
    }

    private static WorkTask NewParent(InMemoryTaskStore store)
    {
        AgentTaskEndpoints.Create(store, Projects, new AgentTaskRequest("P", "parent", "d"));
        return store.Find("P-1")!;
    }

    [Fact]
    public void CreateSubtask_creates_backlog_subtask()
    {
        var store = new InMemoryTaskStore();
        var parent = NewParent(store);

        var result = AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, new AgentSubtaskRequest(" Sub ", " Text "));

        Assert.Equal(201, Status(result));
        var task = store.Find(Prop(result, "key"))!;
        Assert.Equal(parent.Key, task.ParentKey);
        Assert.Equal("P", task.ProjectKey);
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
        Assert.Equal(TaskIssueTypes.SubTask, task.IssueType);
        Assert.Equal("Sub", task.Title);
        Assert.Equal("Text", task.Description);
    }

    [Fact]
    public void CreateSubtask_rejects_subtask_parent()
    {
        var store = new InMemoryTaskStore();
        var parent = NewParent(store);
        var sub = Prop(AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, new AgentSubtaskRequest("a", "b")), "key");
        var count = store.Search(new TaskQuery(["P"])).Count;

        Assert.Equal(400, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, sub, new AgentSubtaskRequest("a", "b"))));
        Assert.Equal(count, store.Search(new TaskQuery(["P"])).Count);
    }

    [Fact]
    public void CreateSubtask_allows_jira_linked_parent()
    {
        var store = new InMemoryTaskStore();
        var parent = NewParent(store);
        store.SetJiraKey(parent.Id, "JIRA-1");

        var result = AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, new AgentSubtaskRequest("a", "b"));

        Assert.Equal(201, Status(result));
        var task = store.Find(Prop(result, "key"))!;
        Assert.Equal(parent.Key, task.ParentKey);
        Assert.Equal(TaskIssueTypes.SubTask, task.IssueType);
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
        Assert.True(string.IsNullOrEmpty(task.JiraKey));
    }

    [Fact]
    public void CreateSubtask_returns_404_for_unknown_invalid_or_out_of_scope_parent()
    {
        var store = new InMemoryTaskStore();
        NewParent(store);
        store.Add("ZZ-1", TaskFlowSteps.Backlog);
        var request = new AgentSubtaskRequest("a", "b");

        Assert.Equal(404, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, "P-99", request)));
        Assert.Equal(404, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, "not a key", request)));
        Assert.Equal(404, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, "ZZ-1", request)));
    }

    [Fact]
    public void CreateSubtask_rejects_invalid_fields()
    {
        var store = new InMemoryTaskStore();
        var parent = NewParent(store);

        Assert.Equal(400, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, new AgentSubtaskRequest("", "b"))));
        Assert.Equal(400, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key,
            new AgentSubtaskRequest(new string('t', AgentTaskEndpoints.MaxTitleLength + 1), "b"))));
        Assert.Equal(400, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, new AgentSubtaskRequest("a", ""))));
        Assert.Equal(400, Status(AgentTaskEndpoints.CreateSubtask(store, Projects, parent.Key, null)));
    }

    [Fact]
    public void CreateSubtask_store_failure_returns_500()
    {
        var result = AgentTaskEndpoints.CreateSubtask(new FailingStore(), Projects, "P-1", new AgentSubtaskRequest("a", "b"));

        Assert.Equal(500, Status(result));
    }

    [Fact]
    public void Store_failure_returns_500_without_details()
    {
        var result = AgentTaskEndpoints.List(new FailingStore(), Projects);

        Assert.Equal(500, Status(result));
        Assert.DoesNotContain("secret", ((IValueHttpResult)result).Value!.ToString());
    }

    private sealed class FailingStore : ITaskStore
    {
        private static Exception Fail() => new InvalidOperationException("Server=secret");
        public IReadOnlyList<TaskFlowStep> GetSteps() => throw Fail();
        public IReadOnlyList<TaskFlag> GetFlags() => throw Fail();
        public IReadOnlyList<WorkTask> Search(TaskQuery query) => throw Fail();
        public WorkTask? Find(string key) => throw Fail();
        public WorkTask? FindById(long id) => throw Fail();
        public WorkTask? FindByCorrelation(string projectKey, string correlationId) => throw Fail();
        public WorkTask Create(NewWorkTask task) => throw Fail();
        public WorkTask CreateLinkedToJira(NewWorkTask task, string jiraKey) => throw Fail();
        public bool Update(string key, string title, string description) => throw Fail();
        public bool Delete(string key) => throw Fail();
        public string MoveTo(string key, string step) => throw Fail();
        public bool AddFlag(string key, string flag) => throw Fail();
        public bool RemoveFlag(string key, string flag) => throw Fail();
        public bool AddBlockerFlag(string key, string flag) => throw Fail();
        public bool RemoveBlockerFlag(string key, string flag) => throw Fail();
        public int ClearFlags(string key) => throw Fail();
        public long AddComment(string key, string author, string body, TaskCommentAuthor authorType = TaskCommentAuthor.Agent, long? replyToId = null) => throw Fail();
        public long? AddSparringComment(string key, string author, string body, long? replyToId = null) => throw Fail();
        public bool ApproveSparringPlan(string key, string author, string body) => throw Fail();
        public IReadOnlyList<TaskComment> GetComments(string key, int? latest = null) => throw Fail();
        public bool Link(string blockerKey, string blockedKey, string origin = TaskLinkOrigins.Manual) => throw Fail();
        public IReadOnlyList<WorkTask> GetRunningTasks(string projectKey, string excludeKey) => throw Fail();
        public IReadOnlyList<string> RemoveQueueLinks(string blockedKey) => throw Fail();
        public IReadOnlyList<TaskComment> GetUnsyncedComments(long taskId) => throw Fail();
        public IReadOnlySet<long> TasksWithUnsyncedComments(IReadOnlyCollection<string> projectKeys) => throw Fail();
        public void MarkCommentSynced(long commentId) => throw Fail();
        public bool SetJiraKey(long taskId, string jiraKey) => throw Fail();
        public bool SetJiraKeyPendingLabelSync(long taskId, string jiraKey, string? jiraSyncedHash) => throw Fail();
        public void SetJiraSyncedHash(long taskId, string hash) => throw Fail();
        public void ReconcileJiraFlagsAndSync(WorkTask expectedTask, IReadOnlyCollection<string> labels, string? jiraSyncedHash) => throw Fail();
        public void SaveStep(TaskFlowStep step) => throw Fail();
        public bool DeleteStep(string key) => throw Fail();
        public void SaveFlag(TaskFlag flag) => throw Fail();
        public bool DeleteFlag(string key) => throw Fail();
    }

    [Fact]
    public void Get_lists_open_queue_and_manual_blockers_separately()
    {
        var store = new InMemoryTaskStore();
        store.Add("P-1");
        store.Add("P-2");
        store.Add("P-3");
        store.Add("P-4", TaskFlowSteps.Done);
        store.Add("P-5", TaskFlowSteps.Done);
        store.Link("P-2", "P-1", TaskLinkOrigins.Queue);
        store.Link("P-3", "P-1", TaskLinkOrigins.Manual);
        store.Link("P-4", "P-1", TaskLinkOrigins.Queue);
        store.Link("P-5", "P-1", TaskLinkOrigins.Manual);

        var json = System.Text.Json.JsonSerializer.Serialize(
            ((IValueHttpResult)AgentTaskEndpoints.Get(store, Projects, "P-1")).Value);

        Assert.Contains("\"queuedBehind\":[\"P-2\"]", json);
        Assert.Contains("\"manualBlockers\":[\"P-3\"]", json);
        Assert.Contains("\"blockers\":[", json);
    }
}
