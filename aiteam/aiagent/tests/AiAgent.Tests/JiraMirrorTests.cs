using AiAgent.Capabilities.Jira;
using AiAgent.Core;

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
        private int _next;

        public Task<string> CreateIssueAsync(
            string projectKey, string title, string description, IReadOnlyCollection<string> labels, string? parentJiraKey,
            CancellationToken cancellationToken)
        {
            if (Fail) throw new HttpRequestException("jira down");
            Calls.Add($"create:{projectKey}:{title}:{string.Join(',', labels)}:{parentJiraKey}");
            return Task.FromResult($"JIRA-{++_next}");
        }

        public Task UpdateIssueAsync(
            string issueKey, string title, string description, IReadOnlyCollection<string> labels, CancellationToken cancellationToken)
        {
            Calls.Add($"update:{issueKey}:{title}:{string.Join(',', labels)}");
            return Task.CompletedTask;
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
}
