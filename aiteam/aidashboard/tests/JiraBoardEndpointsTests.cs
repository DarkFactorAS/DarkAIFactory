using System.Reflection;
using AiDashboard.Agents;
using System.Text.Json;
using AiDashboard.Jira;
using AiTeam.Configuration;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class JiraBoardEndpointsTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class FakeJira(params JiraIssue[] issues) : IJiraBoardClient
    {
        public Exception? Error { get; init; }
        public List<string[]> Calls { get; } = [];

        public Task<IReadOnlyList<JiraIssue>> GetOpenIssuesAsync(
            IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken)
        {
            Calls.Add(projectKeys.ToArray());
            return Error is not null ? throw Error : Task.FromResult<IReadOnlyList<JiraIssue>>(issues);
        }

        public Task<JiraIssue?> GetIssueAsync(string key, CancellationToken cancellationToken) =>
            Error is not null ? throw Error : Task.FromResult(issues.FirstOrDefault(i => i.Key == key));
    }

    private sealed class MappedProjects(Dictionary<string, string> map) : IAgentDefinitionRepository
    {
        public IReadOnlyList<string> ListProjectKeys() => map.Keys.ToList();
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => map;
        public IReadOnlyList<AgentView> List() => [];
        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null) => [];
        public AgentView? Find(long id) => null;
        public bool NameExists(string name, long? excludeId) => false;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> k) => [];
        public IReadOnlyList<string> ListBuilderProjectKeys() => map.Keys.ToList();
        public AgentView Create(AgentWrite agent) => throw new NotSupportedException();
        public AgentView? Update(long id, AgentWrite agent) => throw new NotSupportedException();
        public bool SetEnabled(long id, bool enabled) => false;
        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool SoftDelete(long id) => false;
    }

    [Theory]
    [InlineData("DW", new[] { "DFWEB" }, new[] { "DFWEB" })]
    [InlineData("DW", new[] { "OTHER", "DFWEB" }, new[] { "DFWEB", "OTHER" })]
    [InlineData("dw", new[] { "DFWEB" }, new[] { "DFWEB" })]
    public async Task List_returns_the_dashboard_projects_of_the_issue(string jiraKey, string[] dashboardKeys, string[] expected)
    {
        var projects = new MappedProjects(dashboardKeys.ToDictionary(k => k, _ => jiraKey));

        var json = Json(await JiraBoardEndpoints.ListAsync(
            Configured(), new FakeJira(Issue("DW-1")), new InMemoryTaskStore(), projects, null, None));

        var issue = Assert.Single(json.GetProperty("issues").EnumerateArray());
        Assert.Equal(expected, issue.GetProperty("projectKeys").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    private static async Task<(FakeJira Jira, JsonElement Json)> ListHiddenAsync(Dictionary<string, string> map, string? hidden)
    {
        var jira = new FakeJira(Issue("AAA-1"));
        var json = Json(await JiraBoardEndpoints.ListAsync(
            Configured(), jira, new InMemoryTaskStore(), new MappedProjects(map), hidden, None));
        return (jira, json);
    }

    [Fact]
    public async Task List_leaves_out_jira_keys_of_hidden_projects()
    {
        var (jira, _) = await ListHiddenAsync(new() { ["DFWEB"] = "DW", ["AAA"] = "AAA" }, "DFWEB");
        var keys = Assert.Single(jira.Calls);
        Assert.Equal(["AAA"], keys);
    }

    [Fact]
    public async Task List_keeps_a_shared_jira_key_while_one_project_is_visible()
    {
        var (jira, _) = await ListHiddenAsync(new() { ["DFWEB"] = "DW", ["OTHER"] = "DW" }, "DFWEB");
        Assert.Equal(["DW"], Assert.Single(jira.Calls));
    }

    [Fact]
    public async Task List_returns_empty_without_calling_jira_when_all_projects_are_hidden()
    {
        var (jira, json) = await ListHiddenAsync(new() { ["DFWEB"] = "DW", ["OTHER"] = "DW" }, "DFWEB,OTHER");
        Assert.Empty(jira.Calls);
        Assert.True(json.GetProperty("enabled").GetBoolean());
        Assert.Empty(json.GetProperty("issues").EnumerateArray());
    }

    [Fact]
    public async Task List_hidden_projects_ignore_case_whitespace_and_junk()
    {
        var (jira, _) = await ListHiddenAsync(new() { ["DFWEB"] = "DW", ["AAA"] = "AAA" }, " dfweb ,,UNKNOWN");
        Assert.Equal(["AAA"], Assert.Single(jira.Calls));
    }

    public class TrackingTaskStoreProxy : DispatchProxy
    {
        public ITaskStore Inner { get; set; } = null!;
        public List<string> Writes { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
            {
                throw new InvalidOperationException("The task store method is missing.");
            }

            if (targetMethod.Name is "Create" or "CreateLinkedToJira" or "SetJiraKey" or "SetJiraSyncedHash")
            {
                Writes.Add(targetMethod.Name);
            }

            return targetMethod.Invoke(Inner, args);
        }
    }

    private static IntegrationSettings Configured() => new()
    {
        Jira = new JiraConnectionSettings
        {
            BaseUrl = "https://example.atlassian.net/", Email = "bot@example.com", ApiToken = "secret-token"
        }
    };

    private static JiraIssue Issue(string key, string status = "To Do", string summary = "Summary") =>
        new(key, key[..key.LastIndexOf('-')], summary, "Line one\nLine two", status, "Task", null);

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 200;

    private static JsonElement Json(IResult result) =>
        JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    [Theory]
    [InlineData("", "a@b.c", "t", false)]
    [InlineData("https://x.atlassian.net", "", "t", false)]
    [InlineData("https://x.atlassian.net", "a@b.c", "", false)]
    [InlineData("http://x.atlassian.net", "a@b.c", "t", false)]
    [InlineData("https://" + "user" + "@" + "x.atlassian.net/", "a@b.c", "t", false)]
    [InlineData("not a url", "a@b.c", "t", false)]
    [InlineData("https://x.atlassian.net/", "a@b.c", "t", true)]
    public void Jira_is_configured_only_with_https_url_email_and_token(string url, string email, string token, bool expected)
    {
        var jira = new JiraConnectionSettings { BaseUrl = url, Email = email, ApiToken = token };

        Assert.Equal(expected, jira.IsConfigured);
        Assert.Equal(expected ? "https://x.atlassian.net" : null, jira.PublicBaseUrl);
    }

    [Fact]
    public async Task List_is_disabled_without_jira_and_does_not_call_it()
    {
        var jira = new FakeJira { Error = new InvalidOperationException("must not be called") };

        var result = await JiraBoardEndpoints.ListAsync(
            new IntegrationSettings(), jira, new InMemoryTaskStore(), AgentTaskEndpointsTests.Projects, null, None);

        var json = Json(result);
        Assert.False(json.GetProperty("enabled").GetBoolean());
        Assert.Empty(json.GetProperty("issues").EnumerateArray());
    }

    [Fact]
    public async Task List_hides_jira_issues_connected_to_an_ai_task()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-7", TaskFlowSteps.InProgress);
        store.SetJiraKey(task.Id, "dfai-100");
        var jira = new FakeJira(Issue("DFAI-100"), Issue("DFAI-101"));

        var json = Json(await JiraBoardEndpoints.ListAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, null, None));

        Assert.True(json.GetProperty("enabled").GetBoolean());
        Assert.Equal("https://example.atlassian.net", json.GetProperty("baseUrl").GetString());
        var issues = json.GetProperty("issues").EnumerateArray().ToList();
        var only = Assert.Single(issues);
        Assert.Equal("DFAI-101", only.GetProperty("key").GetString());
        Assert.Equal("https://example.atlassian.net/browse/DFAI-101", only.GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, only.GetProperty("task").ValueKind);
        Assert.DoesNotContain("secret-token", json.ToString());
    }

    [Fact]
    public async Task List_returns_502_without_details_when_jira_fails()
    {
        var jira = new FakeJira { Error = new HttpRequestException("token=secret-token") };

        var result = await JiraBoardEndpoints.ListAsync(Configured(), jira, new InMemoryTaskStore(), AgentTaskEndpointsTests.Projects, null, None);

        Assert.Equal(502, Status(result));
        Assert.DoesNotContain("secret", Json(result).ToString());
    }

    [Fact]
    public async Task Import_creates_a_task_in_the_matching_step_already_synced_with_jira()
    {
        var store = new InMemoryTaskStore();
        var jira = new FakeJira(Issue("DFAI-55", status: "in progress", summary: " Fix login "));

        var result = await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-55", None);

        Assert.Equal(201, Status(result));
        var task = store.Find(Json(result).GetProperty("taskKey").GetString()!)!;
        Assert.Equal(("Fix login", "Line one\nLine two", TaskFlowSteps.InProgress, "DFAI-55"),
            (task.Title, task.Description, task.StepKey, task.JiraKey));
        Assert.False(task.JiraLabelsSynced);
        var jiraStatus = store.GetSteps().Single(s => s.Key == task.StepKey).JiraStatus;
        Assert.Equal(TaskMirrorHash.Compute(task, jiraStatus), task.JiraSyncedHash);

        var again = await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-55", None);
        Assert.Equal(409, Status(again));
    }

    [Fact]
    public async Task Import_uses_one_atomic_store_write_to_create_and_link_the_task()
    {
        var store = DispatchProxy.Create<ITaskStore, TrackingTaskStoreProxy>();
        var tracker = (TrackingTaskStoreProxy)(object)store;
        tracker.Inner = new InMemoryTaskStore();
        var jira = new FakeJira(Issue("DFAI-57"));

        var result = await JiraBoardEndpoints.ImportAsync(
            Configured(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-57", None);

        Assert.Equal(201, Status(result));
        Assert.Equal(["CreateLinkedToJira"], tracker.Writes);
    }

    [Fact]
    public async Task Import_of_unknown_status_goes_to_backlog_and_unknown_projects_are_rejected()
    {
        var store = new InMemoryTaskStore();
        var jira = new FakeJira(Issue("DFAI-56", status: "Triage"), Issue("ZZZ-1"));

        var result = await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-56", None);
        Assert.Equal(TaskFlowSteps.Backlog, store.Find(Json(result).GetProperty("taskKey").GetString()!)!.StepKey);

        Assert.Equal(404, Status(await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "ZZZ-1", None)));
        Assert.Equal(404, Status(await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-99", None)));
        Assert.Equal(404, Status(await JiraBoardEndpoints.ImportAsync(new IntegrationSettings(), jira, store, AgentTaskEndpointsTests.Projects, "DFAI-56", None)));
        Assert.Equal(400, Status(await JiraBoardEndpoints.ImportAsync(Configured(), jira, store, AgentTaskEndpointsTests.Projects, "bad key", None)));
    }

    [Fact]
    public async Task Connect_links_an_unlinked_task_once_and_marks_it_synced()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Selected, "aiagent-analyzed");
        store.Add("DFAI-2");
        var jira = new FakeJira(Issue("DFAI-200"), Issue("DFAI-201"));
        var projects = AgentTaskEndpointsTests.Projects;

        Assert.Equal(200, Status(await JiraBoardEndpoints.ConnectAsync(Configured(), jira, store, projects, "DFAI-200", new("DFAI-1"), None)));
        var task = store.Find("DFAI-1")!;
        Assert.Equal("DFAI-200", task.JiraKey);
        Assert.False(task.JiraLabelsSynced);
        Assert.Equal(TaskMirrorHash.Compute(task with { Flags = [] },
            store.GetSteps().Single(s => s.Key == task.StepKey).JiraStatus), task.JiraSyncedHash);

        // The task already has a Jira issue, and the Jira issue already has a task.
        Assert.Equal(409, Status(await JiraBoardEndpoints.ConnectAsync(Configured(), jira, store, projects, "DFAI-201", new("DFAI-1"), None)));
        Assert.Equal(409, Status(await JiraBoardEndpoints.ConnectAsync(Configured(), jira, store, projects, "DFAI-200", new("DFAI-2"), None)));
        Assert.Equal(404, Status(await JiraBoardEndpoints.ConnectAsync(Configured(), jira, store, projects, "DFAI-201", new("DFAI-9"), None)));
        Assert.Equal(400, Status(await JiraBoardEndpoints.ConnectAsync(Configured(), jira, store, projects, "DFAI-201", new(null), None)));
    }

    [Fact]
    public async Task Connect_rejects_a_task_from_a_different_project()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var jira = new FakeJira(Issue("OTHER-200"));

        var result = await JiraBoardEndpoints.ConnectAsync(
            Configured(), jira, store, AgentTaskEndpointsTests.Projects, "OTHER-200", new("DFAI-1"), None);

        Assert.Equal(400, Status(result));
        Assert.Null(store.Find("DFAI-1")!.JiraKey);
    }

    [Fact]
    public void Adf_description_becomes_plain_text_lines()
    {
        using var doc = JsonDocument.Parse("""
            {"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","text":"Hello "},{"type":"text","text":"world"}]},
              {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"one"}]}]}]},
              {"type":"paragraph","content":[{"type":"text","text":"a"},{"type":"hardBreak"},{"type":"text","text":"b"}]}]}
            """);

        Assert.Equal("Hello world\none\na\nb", JiraBoardClient.AdfToText(doc.RootElement));
    }

    [Fact]
    public void Open_issues_jql_quotes_projects_and_excludes_done()
    {
        Assert.Equal(
            "project in (\"A\", \"B\\\"C\") AND statusCategory != Done ORDER BY updated DESC, key ASC",
            JiraBoardClient.BuildOpenIssuesJql(["A", "B\"C"]));
    }
}
