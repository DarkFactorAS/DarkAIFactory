using System.Net;
using System.Net.Http;
using System.Text;
using AiAgent.Capabilities.Jira;
using AiAgent.Core;
using AiAgent.Providers;

namespace AiAgent.Tests;

public sealed class JiraMirrorTests
{
    private static readonly JiraCapabilityConfig Config = new(new Uri("https://example.atlassian.net"), "a@b.c", "t");

    private static AgentContext Context() =>
        new(new AgentDefinition(1, "a", "r", "b", "Claude", null, true, false), ["DFAI"],
            new ScrumMasterCapabilityTests.AlwaysLock());

    private sealed class FakeMirror : IJiraMirrorClient
    {
        public List<string> Calls { get; } = [];
        public bool Fail { get; set; }
        public HttpStatusCode? RejectWith { get; set; }
        public string? RejectTitle { get; set; }
        public int CreateCalls { get; private set; }
        public IReadOnlyList<string> JiraLabels { get; set; } = [];
        public Action? OnGetLabels { get; set; }
        private int _next;

        public Task<string> CreateIssueAsync(
            string projectKey, string title, string description, IReadOnlyCollection<string> labels, string? parentJiraKey,
            CancellationToken cancellationToken)
        {
            CreateCalls++;
            if (Fail) throw new HttpRequestException("jira down");
            if (RejectWith is { } status && (RejectTitle is null || RejectTitle == title))
                throw new JiraRequestException("create", projectKey, status, "bad field");
            Calls.Add($"create:{projectKey}:{title}:{string.Join(',', labels)}:{parentJiraKey}");
            return Task.FromResult($"JIRA-{++_next}");
        }

        public Task UpdateIssueAsync(
            string issueKey, string title, string description, IReadOnlyCollection<string> labels, CancellationToken cancellationToken)
        {
            Calls.Add($"update:{issueKey}:{title}:{string.Join(',', labels)}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> GetLabelsAsync(string issueKey, CancellationToken cancellationToken)
        {
            Calls.Add($"labels:{issueKey}");
            OnGetLabels?.Invoke();
            return Task.FromResult(JiraLabels);
        }

        public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken)
        {
            Calls.Add($"comment:{issueKey}:{text}");
            return Task.CompletedTask;
        }

        public Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken)
        {
            Calls.Add($"status:{issueKey}:{statusName}");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PlanningSubtaskStartsInBacklogAndMirrorsToTheBacklogJiraStatus()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Selected);
        var key = await new PlanningTaskTracker(store).CreateSubtaskAsync("DFAI-1", "sub", "desc", default);

        Assert.Equal(TaskFlowSteps.Backlog, store.Find(key)!.StepKey);

        var mirror = new FakeMirror();
        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        var status = Assert.Single(mirror.Calls, c => c.StartsWith("status:") && c.EndsWith(":Backlog"));
        Assert.DoesNotContain(mirror.Calls, c => c.Contains("To Do"));
        Assert.NotNull(status);
    }

    [Fact]
    public async Task JiraCallsUseTheJiraProjectKeyAndProjectsWithoutOneAreSkipped()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);
        var mirror = new FakeMirror();
        var jiraKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["DFAI"] = "JP" };
        await new JiraCapability(() => Config, _ => mirror, store, loadJiraProjectKeys: () => jiraKeys)
            .RunCycleAsync(Context(), default);
        Assert.StartsWith("create:JP:", mirror.Calls[0]);

        var other = new FakeMirror();
        await new JiraCapability(() => Config, _ => other, new InMemoryTaskStore(), loadJiraProjectKeys: () => new Dictionary<string, string>())
            .RunCycleAsync(Context(), default);
        Assert.Empty(other.Calls);

        var skippedStore = new InMemoryTaskStore();
        skippedStore.Add("DFAI-1", TaskFlowSteps.Backlog);
        var skipped = new FakeMirror();
        await new JiraCapability(() => Config, _ => skipped, skippedStore, loadJiraProjectKeys: () => new Dictionary<string, string>())
            .RunCycleAsync(Context(), default);
        Assert.Empty(skipped.Calls);
        Assert.Null(skippedStore.Find("DFAI-1")!.JiraKey);
    }

    [Fact]
    public async Task ExistingJiraLabelsAreReconciledBeforeTheTaskIsEnabledAndMarkedSynced()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1", TaskFlowSteps.Backlog, "stale-local-flag");
        Assert.True(store.SetJiraKey(task.Id, "JIRA-1"));
        store.SetJiraSyncedHash(task.Id, TaskMirrorHash.Compute(task with { Flags = [] }, "Backlog"));
        store.MarkJiraLabelsPending(task.Id);
        var mirror = new FakeMirror { JiraLabels = ["aiagent-ignored", "customer-visible"] };
        Assert.Empty(store.Search(new TaskQuery(["DFAI"]) { RequireJiraLabelsSynced = true }));

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        var reconciled = store.Find("DFAI-1")!;
        Assert.Equal(["aiagent-ignored", "customer-visible", "stale-local-flag"], reconciled.Flags);
        Assert.True(reconciled.JiraLabelsSynced);
        Assert.Equal(TaskMirrorHash.Compute(reconciled, "Backlog"), reconciled.JiraSyncedHash);
        Assert.Equal(["labels:JIRA-1"], mirror.Calls);
        Assert.Contains(
            store.Search(new TaskQuery(["DFAI"]) { RequireJiraLabelsSynced = true }),
            candidate => candidate.Key == "DFAI-1");
    }

    [Fact]
    public async Task InvalidJiraLabelLeavesTheTaskGatedAndDoesNotMarkItSynced()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1", TaskFlowSteps.Backlog, "existing");
        Assert.True(store.SetJiraKey(task.Id, "JIRA-1"));
        store.MarkJiraLabelsPending(task.Id);
        var mirror = new FakeMirror { JiraLabels = ["not a valid flag"] };

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        Assert.Equal(["existing"], store.Find("DFAI-1")!.Flags);
        Assert.False(store.Find("DFAI-1")!.JiraLabelsSynced);
        Assert.Empty(store.Search(new TaskQuery(["DFAI"]) { RequireJiraLabelsSynced = true }));
        Assert.Equal(["labels:JIRA-1"], mirror.Calls);
    }

    [Fact]
    public async Task ConcurrentLocalFlagChangeDuringJiraFetchKeepsTaskGatedForRetry()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1", TaskFlowSteps.Backlog, "existing");
        Assert.True(store.SetJiraKey(task.Id, "JIRA-1"));
        store.MarkJiraLabelsPending(task.Id);
        var mirror = new FakeMirror
        {
            JiraLabels = ["from-jira"],
            OnGetLabels = () => store.AddFlag("DFAI-1", "added-during-fetch")
        };

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        var current = store.Find("DFAI-1")!;
        Assert.False(current.JiraLabelsSynced);
        Assert.Equal(["added-during-fetch", "existing"], current.Flags);
        Assert.Empty(store.Search(new TaskQuery(["DFAI"]) { RequireJiraLabelsSynced = true }));
        Assert.Equal(["labels:JIRA-1"], mirror.Calls);
    }

    [Fact]
    public async Task JiraClientReadsLabelsUsingTheIssueLabelsField()
    {
        var handler = new StaticResponseHandler("""{"fields":{"labels":["aiagent-ignored","external"]}}""");
        using var client = new JiraClient(Config, handler);

        var labels = await client.GetLabelsAsync("DFAI-1", default);

        Assert.Equal(["aiagent-ignored", "external"], labels);
        Assert.Equal("/rest/api/3/issue/DFAI-1?fields=labels", handler.RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task JiraClientRejectsMalformedLabelsInsteadOfTreatingThemAsEmpty()
    {
        using var client = new JiraClient(Config, new StaticResponseHandler("""{"fields":{"labels":"malformed"}}"""));

        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetLabelsAsync("DFAI-1", default));
    }

    [Fact]
    public void ConfigIsNullWithoutJiraSettings()
    {
        Assert.Null(JiraCapabilityConfig.TryFrom(new IntegrationSettings()));
        Assert.Null(JiraCapabilityConfig.TryFrom(new IntegrationSettings
        {
            Jira = new JiraSettings { JiraBaseUrl = "https://example.atlassian.net", JiraEmail = "a@b.c" }
        }));
        Assert.Throws<InvalidOperationException>(() => JiraCapabilityConfig.TryFrom(new IntegrationSettings
        {
            Jira = new JiraSettings { JiraBaseUrl = "http://example.atlassian.net", JiraEmail = "a@b.c", JiraApiToken = "t" }
        }));
        var config = JiraCapabilityConfig.TryFrom(new IntegrationSettings
        {
            Jira = new JiraSettings { JiraBaseUrl = "https://example.atlassian.net", JiraEmail = "a@b.c", JiraApiToken = "t" }
        });
        Assert.Equal("Task", config!.TaskIssueType);
    }

    [Fact]
    public async Task WithoutJiraNothingIsWrittenAndTasksStayUnchanged()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var mirror = new FakeMirror();
        var created = false;
        var capability = new JiraCapability(() => null, _ => { created = true; return mirror; }, store);

        await capability.RunCycleAsync(Context(), default);

        Assert.False(created);
        Assert.Null(store.Find("DFAI-1")!.JiraKey);
    }

    [Fact]
    public async Task CreatesTheJiraIssueMovesItAndPostsComments()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview, "aiagent-picked");
        store.AddComment("DFAI-1", "aiAgent", "plan");
        var mirror = new FakeMirror();
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);

        Assert.Equal(
            ["create:DFAI:s:aiagent-picked:", "status:JIRA-1:In Review", "comment:JIRA-1:aiAgent: plan"],
            mirror.Calls);
        Assert.Equal("JIRA-1", store.Find("DFAI-1")!.JiraKey);

        mirror.Calls.Clear();
        await capability.RunCycleAsync(Context(), default);
        Assert.Empty(mirror.Calls);
    }

    [Fact]
    public async Task UpdatesJiraOnlyAfterTheTaskChanged()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var mirror = new FakeMirror();
        var capability = new JiraCapability(() => Config, _ => mirror, store);
        await capability.RunCycleAsync(Context(), default);
        mirror.Calls.Clear();

        store.AddFlag("DFAI-1", "aiagent-failed");
        store.MoveTo("DFAI-1", TaskFlowSteps.Done);
        await capability.RunCycleAsync(Context(), default);

        Assert.Equal(["update:JIRA-1:s:aiagent-failed", "status:JIRA-1:Done"], mirror.Calls);
    }

    [Fact]
    public async Task StepsWithoutJiraStatusAreNotTransitioned()
    {
        var store = new InMemoryTaskStore();
        store.SaveStep(store.Steps.Single(step => step.Key == TaskFlowSteps.Selected) with { JiraStatus = null });
        store.Add("DFAI-1");
        var mirror = new FakeMirror();

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        Assert.Equal(["create:DFAI:s::"], mirror.Calls);
    }

    [Fact]
    public async Task SubtaskWaitsForItsParentIssue()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-2");
        store.Add("DFAI-1");
        store.SetSubtask("DFAI-2", "DFAI-1");
        var mirror = new FakeMirror();
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);
        Assert.Equal(["create:DFAI:s::", "status:JIRA-1:Selected for Development"], mirror.Calls);
        Assert.Null(store.Find("DFAI-2")!.JiraKey);

        mirror.Calls.Clear();
        await capability.RunCycleAsync(Context(), default);
        Assert.Equal(["create:DFAI:s::JIRA-1", "status:JIRA-2:Selected for Development"], mirror.Calls);
    }

    [Fact]
    public async Task SubtaskOfJiraLinkedParentIsCreatedUnderParentIssue()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.SetSubtask("DFAI-2", "DFAI-1");
        store.SetJiraKey(store.Find("DFAI-1")!.Id, "ABC-1");
        var mirror = new FakeMirror();

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);

        var create = Assert.Single(mirror.Calls, c => c.StartsWith("create:DFAI:") && c.EndsWith(":ABC-1"));
        Assert.Equal("create:DFAI:s::ABC-1", create);
        var childKey = store.Find("DFAI-2")!.JiraKey;
        Assert.NotNull(childKey);
        Assert.Contains($"status:{childKey}:Selected for Development", mirror.Calls);
    }

    [Fact]
    public async Task AJiraFailureDoesNotChangeTheTask()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var capability = new JiraCapability(() => Config, _ => new FakeMirror { Fail = true }, store);

        await capability.RunCycleAsync(Context(), default);

        var task = store.Find("DFAI-1")!;
        Assert.Null(task.JiraKey);
        Assert.Equal(TaskFlowSteps.Selected, task.StepKey);
    }

    [Fact]
    public async Task A4xxRejectionIsNotRetriedUntilTheTaskChangesOrTheAgentRestarts()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var mirror = new FakeMirror { RejectWith = HttpStatusCode.BadRequest };
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);
        Assert.Equal(1, mirror.CreateCalls);
        await capability.RunCycleAsync(Context(), default);
        Assert.Equal(1, mirror.CreateCalls);

        store.Update("DFAI-1", "new title", "d");
        await capability.RunCycleAsync(Context(), default);
        Assert.Equal(2, mirror.CreateCalls);

        await new JiraCapability(() => Config, _ => mirror, store).RunCycleAsync(Context(), default);
        Assert.Equal(3, mirror.CreateCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task RetriesTasksJiraFailedWithOtherStatuses(HttpStatusCode status)
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var mirror = new FakeMirror { RejectWith = status };
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);
        await capability.RunCycleAsync(Context(), default);

        Assert.Equal(2, mirror.CreateCalls);
    }

    [Fact]
    public async Task AGenericFailureIsRetriedNextCycle()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var mirror = new FakeMirror { Fail = true };
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);
        await capability.RunCycleAsync(Context(), default);

        Assert.Equal(2, mirror.CreateCalls);
    }

    [Fact]
    public async Task ARejectedTaskDoesNotBlockOtherTasks()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Update("DFAI-1", "bad", "d");
        store.Update("DFAI-2", "good", "d");
        var mirror = new FakeMirror { RejectWith = HttpStatusCode.BadRequest, RejectTitle = "bad" };
        var capability = new JiraCapability(() => Config, _ => mirror, store);

        await capability.RunCycleAsync(Context(), default);
        Assert.Null(store.Find("DFAI-1")!.JiraKey);
        Assert.NotNull(store.Find("DFAI-2")!.JiraKey);

        store.Update("DFAI-2", "good2", "d");
        await capability.RunCycleAsync(Context(), default);
        Assert.Contains(mirror.Calls, c => c.StartsWith("update:JIRA-1:good2"));
        Assert.Equal(2, mirror.CreateCalls);
    }

    private sealed class StaticResponseHandler(string body) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
