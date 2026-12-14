using AiDashboard.Agents;
using AiDashboard.Stats;
using AiTeam.Configuration;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AiDashboard.Tests;

public class SolvedByProjectTests
{
    private sealed class FakeClient(IReadOnlyList<SolvedIssue>? issues = null, Exception? error = null) : ISolvedTaskSource
    {
        public Task<IReadOnlyList<SolvedIssue>> GetSolvedIssuesAsync(IReadOnlyCollection<string> projectKeys, CancellationToken cancellationToken) =>
            error is null ? Task.FromResult(issues ?? []) : Task.FromException<IReadOnlyList<SolvedIssue>>(error);
    }

    private sealed class FakeRepo(params string[] keys) : IAgentDefinitionRepository
    {
        public IReadOnlyList<AgentView> List() => [];
        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null) => [];
        public AgentView? Find(long id) => null;
        public bool NameExists(string name, long? excludeId) => false;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> k) => [];
        public IReadOnlyList<string> ListProjectKeys() => keys;
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => ListProjectKeys().ToDictionary(k => k, k => k);
        public IReadOnlyList<string> ListBuilderProjectKeys() => keys;
        public AgentView Create(AgentWrite agent) => throw new NotSupportedException();
        public AgentView? Update(long id, AgentWrite agent) => throw new NotSupportedException();
        public bool SetEnabled(long id, bool enabled) => false;
        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool SoftDelete(long id) => false;
    }


    private static WorkflowLabels LoadLabels(string agent) => new(
        agent,
        new Dictionary<string, string>
        {
            ["PickupLabel"] = "custom-worker-picked",
            ["PlannedLabel"] = "custom-manager-planned",
            ["AnalyzedLabel"] = "custom-analyzed"
        });

    [Fact]
    public async Task Groups_and_counts_solved_issues_per_project()
    {
        var result = await SolvedByProjectEndpoint.HandleAsync(
            new FakeClient([new("DFAI", true), new("ABC", false), new("DFAI", false), new("DFAI", true)]), new FakeRepo("DFAI"), CancellationToken.None);

        var ok = Assert.IsType<Ok<List<SolvedByProject>>>(result);
        Assert.Equal(
            [new SolvedByProject("ABC", 1, 0, 1), new SolvedByProject("DFAI", 3, 2, 1)],
            ok.Value);
    }

    [Fact]
    public async Task Returns_empty_list_when_nothing_solved()
    {
        var result = await SolvedByProjectEndpoint.HandleAsync(new FakeClient(), new FakeRepo("DFAI"), CancellationToken.None);

        Assert.Empty(Assert.IsType<Ok<List<SolvedByProject>>>(result).Value!);
    }

    [Fact]
    public async Task Client_failure_returns_502_without_leaking_details()
    {
        var result = await SolvedByProjectEndpoint.HandleAsync(
            new FakeClient(error: new HttpRequestException("secret-token")), new FakeRepo("DFAI"), CancellationToken.None);

        var json = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(StatusCodes.Status502BadGateway, json.StatusCode);
        var body = Assert.IsAssignableFrom<IValueHttpResult>(result).Value!.ToString();
        Assert.DoesNotContain("secret-token", body);
    }

    [Fact]
    public async Task Source_counts_done_tasks_with_configured_workflow_flags_as_ai()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done, "custom-analyzed", "x");
        store.Add("DFAI-2", TaskFlowSteps.Done, "ai-ignored");
        store.Add("DFAI-3", TaskFlowSteps.Done);
        store.Add("DFAI-4", TaskFlowSteps.InProgress, "custom-worker-picked");
        store.Add("ABC-1", TaskFlowSteps.Done, "custom-worker-picked");
        var source = new TaskSolvedSource(store, new DashboardSettings(), LoadLabels);

        var issues = await source.GetSolvedIssuesAsync(["DFAI", "ABC"], CancellationToken.None);

        Assert.Equal(
            [new SolvedIssue("ABC", true), new SolvedIssue("DFAI", true), new SolvedIssue("DFAI", false), new SolvedIssue("DFAI", false)],
            issues.OrderBy(i => i.ProjectKey).ThenByDescending(i => i.IsAi).ToList());
    }

    [Fact]
    public async Task Source_uses_labels_replaced_at_runtime_and_falls_back_when_empty()
    {
        var store = new InMemoryTaskStore();
        store.Add("A-1", TaskFlowSteps.Done, "runtime");
        store.Add("A-2", TaskFlowSteps.Done, "custom-analyzed");
        var dashboard = new DashboardSettings { AiLabels = ["runtime"] };
        var source = new TaskSolvedSource(store, dashboard, LoadLabels);

        Assert.Equal([true, false], (await source.GetSolvedIssuesAsync(["A"], CancellationToken.None)).OrderBy(i => i.IsAi ? 0 : 1).Select(i => i.IsAi));

        dashboard.AiLabels = [];
        var issues = await source.GetSolvedIssuesAsync(["A"], CancellationToken.None);
        Assert.Equal(1, issues.Count(i => i.IsAi));
        Assert.Empty(await source.GetSolvedIssuesAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task Json_contract_contains_ai_counts()
    {
        var result = await SolvedByProjectEndpoint.HandleAsync(
            new FakeClient([new("DFAI", true)]), new FakeRepo("DFAI"), CancellationToken.None);

        var ok = Assert.IsType<Ok<List<SolvedByProject>>>(result);
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var json = System.Text.Json.JsonSerializer.Serialize(ok.Value, options);
        Assert.Equal("""[{"project":"DFAI","solvedCount":1,"aiCount":1,"nonAiCount":0}]""", json);
    }

}
