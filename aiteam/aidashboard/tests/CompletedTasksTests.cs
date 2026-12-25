using System.Net;
using AiDashboard.Agents;
using AiDashboard.Stats;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class CompletedTasksTests
{
    // Recent enough to be inside the default 24h window, truncated to whole seconds for exact JSON comparison.
    private static readonly DateTimeOffset Resolved = new(
        DateTimeOffset.UtcNow.AddHours(-2).UtcDateTime.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private sealed class FakeDone(IReadOnlyList<DoneIssue>? issues = null, Exception? error = null) : IDoneTaskSource
    {
        public int Calls { get; private set; }
        public int? LastMaxResults { get; private set; } = -1;
        public TimeSpan? LastWindow { get; private set; }
        public IReadOnlyCollection<string>? LastProjectKeys { get; private set; }

        public Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
            IReadOnlyCollection<string> projectKeys, int? maxResults, CancellationToken cancellationToken,
            TimeSpan? window = null)
        {
            Calls++;
            LastProjectKeys = projectKeys;
            LastWindow = window;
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
        public IReadOnlyList<string>? BuilderKeys { get; init; }
        public IReadOnlyList<AgentView> List() => [];
        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null) => [];
        public AgentView? Find(long id) => null;
        public bool NameExists(string name, long? excludeId) => false;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> k) => [];
        public IReadOnlyList<string> ListProjectKeys() => keys;
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => ListProjectKeys().ToDictionary(k => k, k => k);
        public IReadOnlyList<string> ListBuilderProjectKeys() => BuilderKeys ?? keys;
        public AgentView Create(AgentWrite agent) => throw new NotSupportedException();
        public AgentView? Update(long id, AgentWrite agent) => throw new NotSupportedException();
        public bool SetEnabled(long id, bool enabled) => false;
        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool SoftDelete(long id) => false;
    }

    private static IssueRunTotals Totals(string key, decimal? cost = 1m, long? llm = 60000, double? wall = 90000,
        params string[] agents) =>
        new(key, cost, llm, wall, agents.Length == 0 ? new[] { "Builder" } : agents);

    private static List<DoneIssue> Issues(int count) =>
        Enumerable.Range(1, count).Select(i => new DoneIssue($"DFAI-{i}", $"Summary {i}", Resolved.AddMinutes(-i))).ToList();

    private static async Task<IResult> Handle(FakeDone done, FakeAgents agents, FakeTasks tasks, string? range = null) =>
        await CompletedTasksEndpoint.HandleAsync(done, agents, tasks, CancellationToken.None, range);

    [Theory]
    [InlineData(null)]
    [InlineData("last24Hours")]
    public async Task Last24Hours_is_default_passes_window_drops_older_and_is_not_limited_to_ten(string? range)
    {
        var now = DateTimeOffset.UtcNow;
        var issues = Enumerable.Range(1, 12).Select(i => new DoneIssue($"DFAI-{i}", "s", now.AddMinutes(-i))).ToList();
        issues.Add(new DoneIssue("DFAI-OLD", "old", now.AddHours(-25)));
        var done = new FakeDone(issues);
        var tasks = new FakeTasks(issues.Select(i => Totals(i.Key)).ToList());

        var result = await Handle(done, new FakeAgents("DFAI"), tasks, range);

        Assert.Equal(CompletedTasksEndpoint.Last24Hours, done.LastWindow);
        var list = Assert.IsAssignableFrom<IValueHttpResult>(result).Value as List<CompletedTask>;
        Assert.Equal(12, list!.Count);
        Assert.DoesNotContain(list, t => t.Key == "DFAI-OLD");
    }

    [Fact]
    public async Task Last7Days_passes_filter_drops_older_and_is_not_limited_to_ten()
    {
        var now = DateTimeOffset.UtcNow;
        var issues = Enumerable.Range(1, 12).Select(i => new DoneIssue($"DFAI-{i}", "s", now.AddHours(-i))).ToList();
        issues.Add(new DoneIssue("DFAI-OLD", "old", now.AddDays(-8)));
        var done = new FakeDone(issues);
        var tasks = new FakeTasks(issues.Select(i => Totals(i.Key)).ToList());

        var result = await Handle(done, new FakeAgents("DFAI"), tasks, "last7Days");

        Assert.Equal(CompletedTasksEndpoint.Last7Days, done.LastWindow);
        var list = Assert.IsAssignableFrom<IValueHttpResult>(result).Value as List<CompletedTask>;
        Assert.Equal(12, list!.Count);
        Assert.DoesNotContain(list, t => t.Key == "DFAI-OLD");
    }

    [Fact]
    public async Task Done_source_orders_and_reports_the_time_tasks_entered_a_done_step()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        store.MoveTo("DFAI-1", TaskFlowSteps.Done);
        var firstCompletedAt = store.Find("DFAI-1")!.CompletedAt;

        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.MoveTo("DFAI-2", TaskFlowSteps.Done);
        store.Update("DFAI-1", "Updated after completion", "d");

        var issues = await new TaskDoneSource(store).GetRecentDoneIssuesAsync(["DFAI"], 50, CancellationToken.None);

        Assert.Equal(["DFAI-2", "DFAI-1"], issues.Select(issue => issue.Key));
        Assert.Equal(new DateTimeOffset(firstCompletedAt!.Value), issues[1].CompletedAt);
    }

    [Fact]
    public void Moving_out_of_done_clears_completion_and_reentry_records_a_new_time()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done);
        var firstCompletedAt = store.Find("DFAI-1")!.CompletedAt;

        store.MoveTo("DFAI-1", TaskFlowSteps.InProgress);
        Assert.Null(store.Find("DFAI-1")!.CompletedAt);

        store.MoveTo("DFAI-1", TaskFlowSteps.Done);
        var secondCompletedAt = store.Find("DFAI-1")!.CompletedAt;
        Assert.NotNull(secondCompletedAt);
        Assert.True(secondCompletedAt!.Value > firstCompletedAt!.Value);
    }

    [Fact]
    public void Creating_done_tasks_records_completion_for_explicit_default_and_jira_import_steps()
    {
        var store = new InMemoryTaskStore();
        store.SaveStep(store.Steps.Single(step => step.Key == TaskFlowSteps.Selected) with
        {
            Category = TaskStepCategory.Done,
            IsInitial = true
        });

        var explicitDone = store.Create(new NewWorkTask("DFAI", "Explicit", "d", TaskFlowSteps.Done));
        var defaultDone = store.Create(new NewWorkTask("DFAI", "Default", "d"));
        var importedDone = store.CreateLinkedToJira(
            new NewWorkTask("DFAI", "Imported", "d", TaskFlowSteps.Done), "JIRA-1");

        Assert.NotNull(explicitDone.CompletedAt);
        Assert.NotNull(defaultDone.CompletedAt);
        Assert.NotNull(importedDone.CompletedAt);
    }

    [Theory]
    [InlineData("last7Weeks", 56)]
    [InlineData("last7Months", 220)]
    public async Task Long_ranges_pass_their_window(string range, int days)
    {
        var done = new FakeDone();

        await Handle(done, new FakeAgents("DFAI"), new FakeTasks(), range);

        Assert.Equal(TimeSpan.FromDays(days), done.LastWindow);
    }

    [Theory]
    [InlineData("last7Days", 50, false)]
    [InlineData("last7Weeks", 50, true)]
    [InlineData("last7Months", 50, true)]
    [InlineData("last7Days", 200, false)]
    [InlineData("last7Weeks", 200, false)]
    [InlineData("last7Months", 200, true)]
    public async Task Old_task_is_returned_only_inside_the_range(string range, int daysAgo, bool expected)
    {
        var issues = new List<DoneIssue> { new("DFAI-X", "old", DateTimeOffset.UtcNow.AddDays(-daysAgo)) };
        var done = new FakeDone(issues);

        var result = await Handle(done, new FakeAgents("DFAI"), new FakeTasks([Totals("DFAI-X")]), range);

        var list = Assert.IsAssignableFrom<IValueHttpResult>(result).Value as List<CompletedTask>;
        Assert.Equal(expected, list!.Any(t => t.Key == "DFAI-X"));
    }

    [Fact]
    public async Task Invalid_range_returns_400_with_new_message()
    {
        var result = await Handle(new FakeDone(), new FakeAgents("DFAI"), new FakeTasks(), "allTime");

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        Assert.Contains("range must be 'last24Hours', 'last7Days', 'last7Weeks' or 'last7Months'.",
            System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public async Task Invalid_range_returns_400_without_loading_tasks()
    {
        var done = new FakeDone(Issues(1));

        var result = await Handle(done, new FakeAgents("DFAI"), new FakeTasks(), "allTime");

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, done.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("DFAI,UNKNOWN")]
    [InlineData("DFAI,")]
    public async Task Invalid_projects_return_400_without_loading_tasks(string projects)
    {
        var done = new FakeDone();

        var result = await CompletedTasksEndpoint.HandleAsync(
            done, new FakeAgents("DFAI"), new FakeTasks(), CancellationToken.None, projects: projects);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, done.Calls);
    }

    [Fact]
    public async Task Projects_are_validated_and_intersected_with_builder_projects()
    {
        var done = new FakeDone();
        var agents = new FakeAgents("DFAI", "OTHER", "NO-BUILDER") { BuilderKeys = ["DFAI", "OTHER"] };

        var result = await CompletedTasksEndpoint.HandleAsync(
            done, agents, new FakeTasks(), CancellationToken.None, projects: " other,NO-BUILDER,OTHER ");

        Assert.IsType<Ok<List<CompletedTask>>>(result);
        Assert.Equal(["OTHER"], done.LastProjectKeys);
    }

    [Fact]
    public async Task Omitted_projects_use_all_builder_projects()
    {
        var done = new FakeDone();
        var agents = new FakeAgents("DFAI", "OTHER") { BuilderKeys = ["DFAI"] };

        await Handle(done, agents, new FakeTasks());

        Assert.Equal(["DFAI"], done.LastProjectKeys);
    }

    public async Task Endpoint_maps_wontfix_flag()
    {
        var done = new FakeDone([new DoneIssue("DFAI-1", "s", Resolved, true)]);
        var result = await CompletedTasksEndpoint.HandleAsync(
            done, new FakeAgents("DFAI"), new FakeTasks([Totals("DFAI-1")]), CancellationToken.None);
        var ok = Assert.IsType<Ok<List<CompletedTask>>>(result);
        Assert.True(ok.Value!.Single().WontFix);
    }

    public async Task Joins_totals_and_keeps_done_order()
    {
        var done = new FakeDone([new("DFAI-2", "Two", Resolved), new("DFAI-1", "One", Resolved.AddHours(-3))]);
        var tasks = new FakeTasks([Totals("DFAI-1", 0.5m, 30000, 45000, "Builder", "Review"), Totals("DFAI-2", 2m, 120000, 200000, "ScrumMaster")]);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(done, new FakeAgents("DFAI"), tasks)).Value!;

        Assert.Equal(["DFAI-2", "DFAI-1"], result.Select(t => t.Key));
        Assert.Equal(2m, result[0].CostUsd);
        Assert.Equal(120000, result[0].AiDurationMs);
        Assert.Equal(200000, result[0].WallClockMs);
        Assert.Equal(["Builder", "Review"], result[1].Agents);
        Assert.Null(done.LastMaxResults);
    }

    [Fact]
    public async Task Key_without_agent_runs_is_excluded()
    {
        var done = new FakeDone([new("DFAI-1", "Human only", Resolved), new("DFAI-2", "AI", Resolved.AddMinutes(-1))]);
        var tasks = new FakeTasks([Totals("DFAI-2")]);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(done, new FakeAgents("DFAI"), tasks)).Value!;

        Assert.Equal(["DFAI-2"], result.Select(t => t.Key));
    }

    [Fact]
    public async Task Null_cost_and_time_are_passed_through_as_null_not_zero()
    {
        var done = new FakeDone([new("DFAI-1", "Copilot only", Resolved)]);
        var tasks = new FakeTasks([new("DFAI-1", null, null, null, ["Builder"])]);

        var task = Assert.IsType<Ok<List<CompletedTask>>>(await Handle(done, new FakeAgents("DFAI"), tasks)).Value!.Single();

        Assert.Null(task.CostUsd);
        Assert.Null(task.AiDurationMs);
        Assert.Null(task.WallClockMs);
    }

    [Fact]
    public async Task Shows_all_candidates_with_runs_without_a_cap()
    {
        var issues = Issues(150);
        // Odd keys have no runs; the even ones are shown in source order.
        var totals = issues.Where(i => int.Parse(i.Key[5..]) % 2 == 0).Select(i => Totals(i.Key)).ToList();
        var done = new FakeDone(issues);

        var result = Assert.IsType<Ok<List<CompletedTask>>>(
            await Handle(done, new FakeAgents("DFAI"), new FakeTasks(totals))).Value!;

        Assert.Equal(75, result.Count);
        Assert.Equal("DFAI-2", result[0].Key);
    }

    [Fact]
    public async Task Empty_done_result_returns_empty_list_without_querying_runs()
    {
        var result = await Handle(new FakeDone(), new FakeAgents("DFAI"), new FakeTasks(error: new InvalidOperationException("db")));

        Assert.Empty(Assert.IsType<Ok<List<CompletedTask>>>(result).Value!);
    }

    [Fact]
    public async Task Source_failure_returns_502_without_leaking_details()
    {
        var result = await Handle(
            new FakeDone(error: new HttpRequestException("secret-token")), new FakeAgents("DFAI"), new FakeTasks());

        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, status.StatusCode);
        var body = Assert.IsAssignableFrom<IValueHttpResult>(result).Value!.ToString();
        Assert.DoesNotContain("secret-token", body);
    }

    [Fact]
    public async Task Database_failure_returns_500_without_leaking_details()
    {
        var done = new FakeDone([new("DFAI-1", "x", Resolved)]);
        var result = await Handle(done, new FakeAgents("DFAI"), new FakeTasks(error: new InvalidOperationException("Server=secret")));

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
        builder.Services.AddSingleton<IDoneTaskSource>(new FakeDone([new("DFAI-3", "Done", Resolved)]));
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
            $$"""[{"key":"DFAI-3","summary":"Done","completedAt":"{{Resolved:yyyy-MM-dd'T'HH:mm:ss}}+00:00","costUsd":0.25,"aiDurationMs":1000,"wallClockMs":2000,"agents":["Builder"],"wontFix":false,"jiraKey":null}]""",
            json);
    }

    [Fact]
    public async Task Done_source_filters_projects_before_limiting_candidates()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done);
        for (var i = 1; i <= 60; i++)
        {
            store.Add($"OTHER-{i}", TaskFlowSteps.Done);
        }

        var issues = await new TaskDoneSource(store).GetRecentDoneIssuesAsync(["DFAI"], 50, CancellationToken.None);

        Assert.Equal("DFAI-1", Assert.Single(issues).Key);
    }

    [Fact]
    public async Task Endpoint_binds_selected_projects_from_query_string()
    {
        var done = new FakeDone([new("DFAI-1", "Done", Resolved)]);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IDoneTaskSource>(done);
        builder.Services.AddSingleton<IAgentDefinitionRepository>(new FakeAgents("DFAI", "OTHER"));
        builder.Services.AddSingleton<ICompletedTaskRepository>(new FakeTasks([Totals("DFAI-1")]));
        var app = builder.Build();
        app.MapGet("/api/tasks/completed", CompletedTasksEndpoint.HandleAsync);
        await app.StartAsync();
        await using var _ = app;
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var response = await client.GetAsync("/api/tasks/completed?projects=dfai");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"key\":\"DFAI-1\"", json);
        Assert.Equal(["DFAI"], done.LastProjectKeys);
    }

    private sealed class FakeDay(IReadOnlyList<DayMasterTask> masters) : ICompletedDaySource
    {
        public Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedOnAsync(
            IReadOnlyCollection<string> projectKeys, DateOnly day, CancellationToken cancellationToken) =>
            Task.FromResult(masters);

        public Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedBetweenAsync(
            IReadOnlyCollection<string> projectKeys, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DayMasterTask>>(masters
                .Where(m => m.CompletedAt is { } at && from <= at && at < to).ToList());
    }

    private static Task<IResult> Range(ICompletedDaySource source, FakeTasks tasks, string? from, string? to,
        string? day = null, int? offset = null) =>
        CompletedTasksEndpoint.HandleDetailAsync(source, new FakeAgents("DFAI"), tasks, CancellationToken.None,
            day, offset, null, from, to);

    private static int StatusOf(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;

    private static (InMemoryTaskStore Store, FakeTasks Tasks, string Master, string Sub, string Solo) SeedRangeStore()
    {
        var store = new InMemoryTaskStore();
        var master = store.Create(new NewWorkTask("DFAI", "Master", "", TaskFlowSteps.InProgress));
        var sub = store.Create(new NewWorkTask("DFAI", "Sub", "", TaskFlowSteps.InProgress, TaskIssueTypes.SubTask, master.Key));
        var solo = store.Create(new NewWorkTask("DFAI", "Solo", "", TaskFlowSteps.InProgress));
        store.MoveTo(sub.Key, TaskFlowSteps.Done);
        store.MoveTo(master.Key, TaskFlowSteps.Done);
        store.MoveTo(solo.Key, TaskFlowSteps.Done);
        var tasks = new FakeTasks([Totals(sub.Key, 2m, 2000), Totals(solo.Key, 1m, 100)]);
        return (store, tasks, master.Key, sub.Key, solo.Key);
    }

    private static async Task AssertRangeMatchesDays(DateTimeOffset from, DateTimeOffset to)
    {
        var (store, tasks, _, _, _) = SeedRangeStore();
        var source = new TaskDoneSource(store);
        var range = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Range(source, tasks, from.ToString("o"), to.ToString("o"))).Value!;
        var combined = new List<CompletedDayMasterDto>();
        for (var d = from; d < to; d = d.AddDays(1))
        {
            combined.AddRange(Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
                await Range(source, tasks, null, null, DateOnly.FromDateTime(d.UtcDateTime).ToString("yyyy-MM-dd"), 0)).Value!);
        }

        Assert.Equal(2, range.Count);
        Assert.Equal(combined.Select(m => m.Key).Order(), range.Select(m => m.Key).Order());
        Assert.Equal(combined.Sum(m => m.CostUsd), range.Sum(m => m.CostUsd));
        Assert.Equal(combined.Sum(m => m.AiDurationMs), range.Sum(m => m.AiDurationMs));
    }

    [Fact]
    public async Task Detail_range_of_seven_days_matches_single_days()
    {
        await AssertRangeMatchesDays(
            new DateTimeOffset(2025, 12, 29, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Detail_range_of_calendar_month_matches_single_days()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await AssertRangeMatchesDays(start, start.AddMonths(1));
    }

    [Fact]
    public async Task Detail_range_master_without_own_totals_uses_subtask_totals()
    {
        var (store, tasks, master, _, _) = SeedRangeStore();

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Range(new TaskDoneSource(store), tasks, "2025-12-31T00:00:00Z", "2026-01-02T00:00:00Z")).Value!;

        var dto = list.Single(m => m.Key == master);
        Assert.Equal(2m, dto.CostUsd);
        Assert.Equal(2000, dto.AiDurationMs);
    }

    [Fact]
    public async Task Detail_range_does_not_list_subtasks_whose_master_is_outside()
    {
        var (store, tasks, _, _, _) = SeedRangeStore();
        var source = new TaskDoneSource(store);
        var sub = store.Search(new TaskQuery(["DFAI"])).Single(t => t.IsSubTask);
        var master = store.Search(new TaskQuery(["DFAI"])).Single(t => t.Key == sub.ParentKey);
        var subAt = new DateTimeOffset(DateTime.SpecifyKind(sub.CompletedAt!.Value, DateTimeKind.Utc));
        var masterAt = new DateTimeOffset(DateTime.SpecifyKind(master.CompletedAt!.Value, DateTimeKind.Utc));
        Assert.True(subAt < masterAt);

        // Window ends between the sub-task's and the master's completion.
        var masters = await source.GetMastersCompletedBetweenAsync(
            ["DFAI"], subAt.AddHours(-1), subAt.AddMilliseconds(500), CancellationToken.None);

        Assert.Empty(masters);
    }

    [Fact]
    public async Task Detail_range_of_33_days_returns_400() =>
        Assert.Equal(400, StatusOf(await Range(new FakeDay([]), new FakeTasks(), "2026-01-01T00:00:00Z", "2026-02-03T00:00:00Z")));

    [Fact]
    public async Task Detail_day_with_range_returns_400() =>
        Assert.Equal(400, StatusOf(await Range(new FakeDay([]), new FakeTasks(), "2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", "2026-01-01")));

    [Fact]
    public async Task Detail_range_to_not_after_from_returns_400() =>
        Assert.Equal(400, StatusOf(await Range(new FakeDay([]), new FakeTasks(), "2026-01-02T00:00:00Z", "2026-01-02T00:00:00Z")));

    [Fact]
    public async Task Detail_range_with_only_from_returns_400() =>
        Assert.Equal(400, StatusOf(await Range(new FakeDay([]), new FakeTasks(), "2026-01-01T00:00:00Z", null)));

    [Fact]
    public async Task Detail_range_with_offset_returns_400() =>
        Assert.Equal(400, StatusOf(await Range(new FakeDay([]), new FakeTasks(), "2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", null, 60)));

    private static Task<IResult> Detail(ICompletedDaySource source, FakeTasks tasks, string? day) =>
        CompletedTasksEndpoint.HandleDetailAsync(source, new FakeAgents("DFAI"), tasks, CancellationToken.None, day);

    [Fact]
    public async Task Detail_master_with_subtasks_done_other_days_rolls_up_totals()
    {
        var source = new FakeDay([new DayMasterTask("DFAI-1", "Master", "Desc",
            [new DaySubtask("DFAI-2", "Sub A"), new DaySubtask("DFAI-3", "Sub B")])]);
        var tasks = new FakeTasks([Totals("DFAI-1", 1m, 1000), Totals("DFAI-2", 2m, 2000), Totals("DFAI-3", 0.5m, 500)]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(await Detail(source, tasks, "2026-01-02")).Value!;

        var master = Assert.Single(list);
        Assert.Equal("Desc", master.Description);
        Assert.Equal(3.5m, master.CostUsd);
        Assert.Equal(3500, master.AiDurationMs);
        Assert.Equal(["DFAI-2", "DFAI-3"], master.Subtasks.Select(s => s.Key));
        Assert.Equal(2m, master.Subtasks[0].CostUsd);
    }

    [Fact]
    public async Task Detail_master_without_subtasks_uses_own_totals()
    {
        var source = new FakeDay([new DayMasterTask("DFAI-1", "Solo", "d", [])]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Detail(source, new FakeTasks([Totals("DFAI-1", 1.5m, 10)]), "2026-01-02")).Value!;

        Assert.Equal(1.5m, list.Single().CostUsd);
        Assert.Empty(list.Single().Subtasks);
    }

    [Fact]
    public async Task Detail_sorts_masters_by_key()
    {
        var source = new FakeDay([new DayMasterTask("DFAI-B", "b", "", []), new DayMasterTask("DFAI-A", "a", "", [])]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Detail(source, new FakeTasks(), "2026-01-02")).Value!;

        Assert.Equal(["DFAI-A", "DFAI-B"], list.Select(m => m.Key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-13-01")]
    [InlineData("02/01/2026")]
    public async Task Detail_invalid_day_returns_400(string? day)
    {
        var result = await Detail(new FakeDay([]), new FakeTasks(), day);

        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }

    [Fact]
    public async Task Done_source_day_detail_excludes_subtask_only_days_and_includes_all_subtasks()
    {
        var store = new InMemoryTaskStore();
        var master = store.Create(new NewWorkTask("DFAI", "Master", "Master desc", TaskFlowSteps.InProgress));
        var subA = store.Create(new NewWorkTask("DFAI", "A", "", TaskFlowSteps.InProgress, TaskIssueTypes.SubTask, master.Key));
        var subB = store.Create(new NewWorkTask("DFAI", "B", "", TaskFlowSteps.Selected, TaskIssueTypes.SubTask, master.Key));
        var onlySubsMaster = store.Create(new NewWorkTask("DFAI", "Other", "", TaskFlowSteps.InProgress));
        var orphanSub = store.Create(new NewWorkTask("DFAI", "C", "", TaskFlowSteps.InProgress, TaskIssueTypes.SubTask, onlySubsMaster.Key));
        store.MoveTo(subA.Key, TaskFlowSteps.Done);
        store.MoveTo(orphanSub.Key, TaskFlowSteps.Done);
        store.MoveTo(master.Key, TaskFlowSteps.Done);
        var today = DateOnly.FromDateTime(store.Find(master.Key)!.CompletedAt!.Value);
        var source = new TaskDoneSource(store);

        var masters = await source.GetMastersCompletedOnAsync(["DFAI"], today, CancellationToken.None);
        var none = await source.GetMastersCompletedOnAsync(["DFAI"], today.AddDays(-5), CancellationToken.None);

        var result = Assert.Single(masters);
        Assert.Equal(master.Key, result.Key);
        Assert.Equal("Master desc", result.Description);
        Assert.Equal([subA.Key, subB.Key], result.Subtasks.Select(s => s.Key));
        Assert.Empty(none);
    }

    private static DayMasterTask MasterAt(string key, DateTimeOffset? at) => new(key, key, "", [], at);

    private static readonly DateTimeOffset Day = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Detail_orders_masters_newest_completed_first()
    {
        var source = new FakeDay([
            MasterAt("DFAI-A", Day.AddHours(9)), MasterAt("DFAI-B", Day.AddHours(15)), MasterAt("DFAI-C", Day.AddHours(12))]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Detail(source, new FakeTasks(), "2026-01-02")).Value!;

        Assert.Equal(["DFAI-B", "DFAI-C", "DFAI-A"], list.Select(m => m.Key));
    }

    [Fact]
    public async Task Detail_ties_by_key_ignoring_case_and_missing_completion_last()
    {
        var source = new FakeDay([
            MasterAt("DFAI-9", null), MasterAt("dfai-b", Day.AddHours(9)), MasterAt("DFAI-A", Day.AddHours(9)),
            MasterAt("DFAI-1", null)]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Detail(source, new FakeTasks(), "2026-01-02")).Value!;

        Assert.Equal(["DFAI-A", "dfai-b", "DFAI-1", "DFAI-9"], list.Select(m => m.Key));
    }

    [Fact]
    public async Task Detail_json_contains_completedAt_as_utc_instant()
    {
        var at = new DateTimeOffset(2026, 1, 2, 15, 30, 0, TimeSpan.Zero);
        var source = new FakeDay([MasterAt("DFAI-1", at), MasterAt("DFAI-2", null)]);

        var list = Assert.IsType<Ok<List<CompletedDayMasterDto>>>(
            await Detail(source, new FakeTasks(), "2026-01-02")).Value!;
        var json = System.Text.Json.JsonSerializer.Serialize(
            list, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var first = doc.RootElement[0].GetProperty("completedAt").GetDateTimeOffset();
        Assert.Equal(at, first);
        Assert.Equal(TimeSpan.Zero, first.Offset);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement[1].GetProperty("completedAt").ValueKind);
    }

    [Fact]
    public async Task Done_source_fills_completedAt_as_utc()
    {
        var store = new InMemoryTaskStore();
        var master = store.Create(new NewWorkTask("DFAI", "Master", "", TaskFlowSteps.InProgress));
        store.MoveTo(master.Key, TaskFlowSteps.Done);
        var stored = store.Find(master.Key)!.CompletedAt!.Value;
        var day = DateOnly.FromDateTime(stored);

        var masters = await new TaskDoneSource(store).GetMastersCompletedOnAsync(["DFAI"], day, CancellationToken.None);

        var result = Assert.Single(masters);
        Assert.NotNull(result.CompletedAt);
        Assert.Equal(TimeSpan.Zero, result.CompletedAt!.Value.Offset);
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(stored, stored.Kind == DateTimeKind.Local ? DateTimeKind.Local : DateTimeKind.Utc)).UtcDateTime,
            result.CompletedAt.Value.UtcDateTime);
    }
}
