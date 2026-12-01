using System.Net;
using System.Text;
using AiDashboard.Agents;
using AiDashboard.Stats;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class CompletedTasksTests
{
    private static readonly DateTimeOffset Resolved = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private sealed class FakeJira(IReadOnlyList<DoneIssue>? issues = null, Exception? error = null) : IJiraDoneIssueClient
    {
        public int Calls { get; private set; }
        public int LastMaxResults { get; private set; }
        public int? LastLastDays { get; private set; }

        public Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
            IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken,
            int? lastDays = null)
        {
            Calls++;
            LastLastDays = lastDays;
            LastMaxResults = maxResults;
            return error is null ? Task.FromResult(issues ?? []) : Task.FromException<IReadOnlyList<DoneIssue>>(error);
        }
    }

    private sealed class FakeTasks(IReadOnlyList<IssueRunTotals>? totals = null, Exception? error = null) : ICompletedTaskRepository
    {
        public IReadOnlyList<IssueRunTotals> ListIssueTotals(IReadOnlyCollection<string> issueKeys) =>
            error is not null ? throw error : totals ?? [];
    }

    private sealed class FakeAgents(params string[] keys) : IAgentDefinitionRepository
    {
        public IReadOnlyList<AgentView> List() => [];
        public IReadOnlyList<LlmModelView> ListModels() => [];
        public AgentView? Find(long id) => null;
        public bool NameExists(string name, long? excludeId) => false;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> k) => [];
        public IReadOnlyList<string> ListProjectKeys() => keys;
        public IReadOnlyList<string> ListBuilderProjectKeys() => keys;
        public AgentView Create(AgentWrite agent) => throw new NotSupportedException();
        public AgentView? Update(long id, AgentWrite agent) => throw new NotSupportedException();
        public bool SetEnabled(long id, bool enabled) => false;
        public bool SoftDelete(long id) => false;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static IntegrationSettings Settings() => new()
    {
        Jira = new JiraSettings { JiraBaseUrl = "https://example.atlassian.net", JiraEmail = "a@b.c", JiraApiToken = "secret-token" }
    };

    private static IssueRunTotals Totals(string key, decimal? cost = 1m, long? llm = 60000, double? wall = 90000,
        params string[] agents) =>
        new(key, cost, llm, wall, agents.Length == 0 ? new[] { "Builder" } : agents);

    private static List<DoneIssue> Issues(int count) =>
        Enumerable.Range(1, count).Select(i => new DoneIssue($"DFAI-{i}", $"Summary {i}", Resolved.AddMinutes(-i))).ToList();

    private static async Task<IResult> Handle(FakeJira jira, FakeAgents agents, FakeTasks tasks, string? range = null) =>
        await CompletedTasksEndpoint.HandleAsync(jira, agents, tasks, CancellationToken.None, range);

    [Theory]
    [InlineData(null)]
    [InlineData("allTime")]
    public async Task All_time_and_missing_range_do_not_filter_by_date(string? range)
    {
        var jira = new FakeJira(Issues(12));
        var tasks = new FakeTasks(Enumerable.Range(1, 12).Select(i => Totals($"DFAI-{i}")).ToList());

        var result = await Handle(jira, new FakeAgents("DFAI"), tasks, range);

        Assert.Null(jira.LastLastDays);
        var list = Assert.IsAssignableFrom<IValueHttpResult>(result).Value as List<CompletedTask>;
        Assert.Equal(CompletedTasksEndpoint.MaxTasks, list!.Count);
    }

    [Fact]
    public async Task Last7Days_passes_filter_drops_older_and_is_not_limited_to_ten()
    {
        var now = DateTimeOffset.UtcNow;
        var issues = Enumerable.Range(1, 12).Select(i => new DoneIssue($"DFAI-{i}", "s", now.AddHours(-i))).ToList();
        issues.Add(new DoneIssue("DFAI-OLD", "old", now.AddDays(-8)));
        var jira = new FakeJira(issues);
        var tasks = new FakeTasks(issues.Select(i => Totals(i.Key)).ToList());

        var result = await Handle(jira, new FakeAgents("DFAI"), tasks, "last7Days");

        Assert.Equal(CompletedTasksEndpoint.RecentDays, jira.LastLastDays);
        var list = Assert.IsAssignableFrom<IValueHttpResult>(result).Value as List<CompletedTask>;
        Assert.Equal(12, list!.Count);
        Assert.DoesNotContain(list, t => t.Key == "DFAI-OLD");
    }

    [Fact]
    public async Task Invalid_range_returns_400_without_calling_jira()
    {
        var jira = new FakeJira(Issues(1));

        var result = await Handle(jira, new FakeAgents("DFAI"), new FakeTasks(), "yesterday");

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, jira.Calls);
    }

    [Fact]
    public async Task Client_adds_resolutiondate_clause_before_order_by_for_last_days()
    {
        var handler = new StubHandler(_ => Json("""{"issues":[]}"""));
        using var client = new JiraDoneIssueClient(Settings(), handler);

        await client.GetRecentDoneIssuesAsync(["DFAI"], 50, CancellationToken.None, 7);

        var query = Uri.UnescapeDataString(handler.Requests.Single().Query);
        Assert.Contains("project in (\"DFAI\") AND resolutiondate >= -7d " + JiraDoneIssueClient.NewestFirst, query);
    }

    [Fact]
    public void Jql_is_done_category_filtered_by_escaped_projects_and_newest_first()
    {
        var jql = JiraSolvedClient.BuildJql(["DFAI", "A\"B"]) + " " + JiraDoneIssueClient.NewestFirst;

        Assert.Equal(
            "statusCategory = Done AND project in (\"DFAI\", \"A\\\"B\") ORDER BY resolutiondate DESC, updated DESC",
            jql);
    }

    [Fact]
    public async Task Client_requests_only_needed_fields_with_done_jql_and_parses_issues()
    {
        var handler = new StubHandler(_ => Json("""
            {"issues":[{"key":"DFAI-7","fields":{"summary":"Fix it","resolutiondate":"2026-11-30T10:00:00.000+0000","updated":"2026-11-30T11:00:00.000+0000"}}]}
            """));
        using var client = new JiraDoneIssueClient(Settings(), handler);

        var issues = await client.GetRecentDoneIssuesAsync(["DFAI"], 50, CancellationToken.None);

        var query = Uri.UnescapeDataString(handler.Requests.Single().Query);
        Assert.Contains("statusCategory = Done AND project in (\"DFAI\")", query);
        Assert.Contains("ORDER BY resolutiondate DESC, updated DESC", query);
        Assert.Contains("fields=summary,resolutiondate,updated&maxResults=50", handler.Requests.Single().Query);
        Assert.Equal("DFAI-7", issues.Single().Key);
        Assert.Equal("Fix it", issues.Single().Summary);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero), issues.Single().CompletedAt);
    }

    [Fact]
    public async Task Client_without_projects_makes_no_request()
    {
        var handler = new StubHandler(_ => Json("""{"issues":[]}"""));
        using var client = new JiraDoneIssueClient(Settings(), handler);

        Assert.Empty(await client.GetRecentDoneIssuesAsync([], 50, CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Joins_totals_and_keeps_jira_order()
    {
        var jira = new FakeJira([new("DFAI-2", "Two", Resolved), new("DFAI-1", "One", Resolved.AddDays(-1))]);
        var tasks = new FakeTasks([Totals("DFAI-1", 0.5m, 30000, 45000, "Builder", "Review"), Totals("DFAI-2", 2m, 120000, 200000, "Jira")]);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(jira, new FakeAgents("DFAI"), tasks)).Value!;

        Assert.Equal(["DFAI-2", "DFAI-1"], result.Select(t => t.Key));
        Assert.Equal(2m, result[0].CostUsd);
        Assert.Equal(120000, result[0].AiDurationMs);
        Assert.Equal(200000, result[0].WallClockMs);
        Assert.Equal(["Builder", "Review"], result[1].Agents);
        Assert.Equal(50, jira.LastMaxResults);
    }

    [Fact]
    public async Task Key_without_agent_runs_is_excluded()
    {
        var jira = new FakeJira([new("DFAI-1", "Human only", Resolved), new("DFAI-2", "AI", Resolved.AddMinutes(-1))]);
        var tasks = new FakeTasks([Totals("DFAI-2")]);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(jira, new FakeAgents("DFAI"), tasks)).Value!;

        Assert.Equal(["DFAI-2"], result.Select(t => t.Key));
    }

    [Fact]
    public async Task Null_cost_and_time_are_passed_through_as_null_not_zero()
    {
        var jira = new FakeJira([new("DFAI-1", "Copilot only", Resolved)]);
        var tasks = new FakeTasks([new("DFAI-1", null, null, null, ["Builder"])]);

        var task = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(jira, new FakeAgents("DFAI"), tasks)).Value!.Single();

        Assert.Null(task.CostUsd);
        Assert.Null(task.AiDurationMs);
        Assert.Null(task.WallClockMs);
    }

    [Fact]
    public async Task Shows_at_most_ten_newest_tasks_that_have_runs()
    {
        var issues = Issues(CompletedTasksEndpoint.CandidateLimit);
        // Odd keys have no runs; the first ten with runs are the even ones, in Jira order.
        var totals = issues.Where(i => int.Parse(i.Key[5..]) % 2 == 0).Select(i => Totals(i.Key)).ToList();
        var jira = new FakeJira(issues);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(
            await Handle(jira, new FakeAgents("DFAI"), new FakeTasks(totals))).Value!;

        Assert.Equal(10, result.Count);
        Assert.Equal(["DFAI-2", "DFAI-4", "DFAI-6", "DFAI-8", "DFAI-10", "DFAI-12", "DFAI-14", "DFAI-16", "DFAI-18", "DFAI-20"],
            result.Select(t => t.Key));
    }

    [Fact]
    public async Task Empty_jira_result_returns_empty_list_without_querying_runs()
    {
        var result = await Handle(new FakeJira(), new FakeAgents("DFAI"), new FakeTasks(error: new InvalidOperationException("db")));

        Assert.Empty(Assert.IsType<Ok<List<CompletedTask>>>(result).Value!);
    }

    [Fact]
    public async Task Jira_failure_returns_502_without_leaking_details()
    {
        var result = await Handle(
            new FakeJira(error: new HttpRequestException("secret-token")), new FakeAgents("DFAI"), new FakeTasks());

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, status.StatusCode);
        var body = Assert.IsAssignableFrom<IValueHttpResult>(result).Value!.ToString();
        Assert.DoesNotContain("secret-token", body);
    }

    [Fact]
    public async Task Database_failure_returns_500_without_leaking_details()
    {
        var jira = new FakeJira([new("DFAI-1", "x", Resolved)]);
        var result = await Handle(jira, new FakeAgents("DFAI"), new FakeTasks(error: new InvalidOperationException("Server=secret")));

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, status.StatusCode);
        var body = Assert.IsAssignableFrom<IValueHttpResult>(result).Value?.ToString() ?? string.Empty;
        Assert.DoesNotContain("secret", body);
    }

    [Fact]
    public async Task Endpoint_is_public_and_returns_json_contract()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IJiraDoneIssueClient>(new FakeJira([new("DFAI-3", "Done", Resolved)]));
        builder.Services.AddSingleton<IAgentDefinitionRepository>(new FakeAgents("DFAI"));
        builder.Services.AddSingleton<ICompletedTaskRepository>(new FakeTasks([
            new("DFAI-3", 0.25m, 1000, 2000, ["Builder"])]));
        var app = builder.Build();
        app.MapGet("/api/tasks/completed", CompletedTasksEndpoint.HandleAsync);
        await app.StartAsync();
        await using var _ = app;
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var response = await client.GetAsync("/api/tasks/completed");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """[{"key":"DFAI-3","summary":"Done","completedAt":"2026-11-30T10:00:00+00:00","costUsd":0.25,"aiDurationMs":1000,"wallClockMs":2000,"agents":["Builder"]}]""",
            json);
    }
}
