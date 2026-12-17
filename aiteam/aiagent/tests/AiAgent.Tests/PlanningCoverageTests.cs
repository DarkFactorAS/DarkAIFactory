using AiAgent.Capabilities.Planning;
using AiAgent.Core;
using AiAgent.Repositories;
using AiTeam.Tasks;

namespace AiAgent.Tests;

public sealed class PlanningCoverageTests
{
    private static TriageResult Parse(string json) => TriageResult.Parse(json);

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"decision":"bogus"}""")]
    [InlineData("""{"decision":"clarify"}""")]
    [InlineData("""{"decision":"analysis_only"}""")]
    [InlineData("""{"decision":"small"}""")]
    [InlineData("""{"decision":"needs_approval"}""")]
    [InlineData("""{"decision":"split","subtasks":[{"title":"a","description":"d"}]}""")]
    [InlineData("""{"decision":"split","plan":"p"}""")]
    [InlineData("""{"decision":"create_tasks"}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":["zzz"]}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":["a"]}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d"},{"title":"A","description":"d"}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":["b"]},{"title":"b","description":"d","dependsOn":["a"]}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":"x"}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[1]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"","description":"d"}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":"a"}]}""")]
    [InlineData("""{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":[1]}]}""")]
    public void ParseRejectsInvalidDocuments(string json) =>
        Assert.Throws<InvalidDataException>(() => Parse(json));

    [Fact]
    public void ParseRejectsTooManyItems()
    {
        var tasks = string.Join(',', Enumerable.Range(0, TriageResult.MaximumTasks + 1)
            .Select(i => $$"""{"title":"t{{i}}","description":"d"}"""));
        Assert.Throws<InvalidDataException>(() => Parse($$"""{"decision":"create_tasks","tasks":[{{tasks}}]}"""));
    }

    [Fact]
    public void ParseAcceptsNullListsAndOrdersDependencies()
    {
        var result = Parse("""
            {"decision":"split","plan":"p","questions":null,"subtasks":[
              {"title":"second","description":"d","dependsOn":["First"," "]},
              {"title":"first","description":"d","dependsOn":null}],"tasks":null,"riskAreas":["x"]}
            """);

        Assert.Equal([1, 0], result.ExecutionOrder());
        Assert.Empty(result.Tasks);
        Assert.Empty(result.TaskExecutionOrder());
        Assert.Equal(["x"], result.RiskAreas);
    }

    [Fact]
    public void TryParseHandlesFencesAndPlainText()
    {
        Assert.False(TriageResult.TryParse("Just a plan.", out var none));
        Assert.Null(none);
        Assert.True(TriageResult.TryParse("```json\n{\"decision\":\"small\",\"plan\":\"p\"}\n```", out var fenced));
        Assert.Equal(TriageDecision.Small, fenced!.Decision);
        Assert.False(TriageResult.TryParse("```\nplain text\n```", out _));
        Assert.False(TriageResult.TryParse("```no newline", out _));
        Assert.Throws<InvalidDataException>(() => TriageResult.TryParse("```json {\"a\":1}", out _));
    }

    [Fact]
    public void MarkersRoundTrip()
    {
        foreach (var decision in Enum.GetValues<TriageDecision>())
        {
            var stored = TriageResult.MarkerFor(decision) + "\nplan";
            Assert.Equal(decision, TriageResult.ReadMarker(stored));
            Assert.Equal("plan", TriageResult.StripMarker(stored));
        }

        Assert.Null(TriageResult.ReadMarker("plan"));
        Assert.Equal("plan", TriageResult.StripMarker("plan"));
    }

    [Theory]
    [InlineData("Claude", "claude")]
    [InlineData(" anthropic ", "claude")]
    [InlineData("Copilot", "copilot")]
    [InlineData("GitHub", "copilot")]
    public void NormalizeProviderMapsAliases(string input, string expected) =>
        Assert.Equal(expected, RunnerPlanningRunner.NormalizeProvider(input));

    [Fact]
    public void NormalizeProviderRejectsUnknown() =>
        Assert.Throws<InvalidOperationException>(() => RunnerPlanningRunner.NormalizeProvider("gpt"));

    [Fact]
    public void PlanStoreFindReturnsNullWhenMissingAndMapsWhenPresent()
    {
        var repository = new FakePlanRepository();
        var store = new AgentPlanStore(repository, 1);
        Assert.Null(store.Find("DFAI-1"));

        store.Save(5, "DFAI-1", "plan", "hash", "upd");
        var found = store.Find("DFAI-1");
        Assert.Equal("plan", found!.Plan);
        store.MarkPostedToJira("DFAI-1", "hash");
        store.ReplacePlan("DFAI-1", "hash", "plan2");
        store.RebindProject(6, "DFAI-1");
        store.MarkHumanGated("DFAI-1", "why");
        Assert.Equal("plan2", store.Find("DFAI-1")!.Plan);
    }

    [Fact]
    public void BuildCommentsDoesNotSplitSurrogatePairs()
    {
        var text = new string('a', 23_999) + "\U0001F600" + "tail";
        var comments = PlanningPrompts.BuildPlanComments(text);

        Assert.Equal(2, comments.Count);
        Assert.All(comments, comment => Assert.DoesNotContain('�', comment));
        Assert.EndsWith("a", comments[0]);
    }

    private static readonly WorkflowLabels Labels = new("Planning", new Dictionary<string, string>
    {
        ["PlannedLabel"] = "planned", ["AnalyzedLabel"] = "analyzed", ["PickupLabel"] = "pick", ["FailureLabel"] = "fail"
    });

    private static ManagerProject Project(string url = "https://github.com/o/r", string key = "DFAI") =>
        new(1, key, url);

    [Theory]
    [InlineData("http://github.com/o/r")]
    [InlineData("https://gitlab.com/o/r")]
    [InlineData("https://github.com/o")]
    [InlineData("https://github.com/o/r/extra")]
    [InlineData("nonsense")]
    public void ConfigurationRejectsBadRepositoryUrls(string url) =>
        Assert.Throws<InvalidOperationException>(() =>
            PlanningConfiguration.Load(new IntegrationSettings(), Project(url), Labels));

    [Fact]
    public void ConfigurationRejectsEmptyProjectKey() =>
        Assert.Throws<InvalidOperationException>(() =>
            PlanningConfiguration.Load(new IntegrationSettings(), Project(key: "  "), Labels));

    [Fact]
    public void ConfigurationRejectsDuplicateOrWhitespaceLabels()
    {
        var duplicate = new WorkflowLabels("Planning", new Dictionary<string, string>
        {
            ["PlannedLabel"] = "x", ["AnalyzedLabel"] = "x", ["PickupLabel"] = "pick", ["FailureLabel"] = "fail"
        });
        Assert.Throws<InvalidOperationException>(() =>
            PlanningConfiguration.Load(new IntegrationSettings(), Project(), duplicate));
        var spaced = new WorkflowLabels("Planning", new Dictionary<string, string>
        {
            ["PlannedLabel"] = "a b", ["AnalyzedLabel"] = "x", ["PickupLabel"] = "pick", ["FailureLabel"] = "fail"
        });
        Assert.Throws<InvalidOperationException>(() =>
            PlanningConfiguration.Load(new IntegrationSettings(), Project(), spaced));
    }

    [Fact]
    public void ConfigurationRejectsInvalidAutoApproveValue()
    {
        var settings = new IntegrationSettings { Jira = new JiraSettings { JiraAutoApproveSmallChanges = "maybe" } };
        Assert.Throws<InvalidOperationException>(() => PlanningConfiguration.Load(settings, Project(), Labels));
    }

    [Fact]
    public void ConfigurationLoadsDefaults()
    {
        var configuration = PlanningConfiguration.Load(new IntegrationSettings(), Project(), Labels);

        Assert.Equal(PlanningConfiguration.DefaultApprovedLabel, configuration.ApprovedLabel);
        Assert.True(configuration.AutoApproveSmallChanges);
        Assert.Equal("planned", configuration.PickupLabel);
        Assert.Equal("pick", configuration.WorkerPickupLabel);
    }
}
