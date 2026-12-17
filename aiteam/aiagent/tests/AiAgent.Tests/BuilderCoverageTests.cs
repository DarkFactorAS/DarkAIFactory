using AiAgent.Capabilities.Builder;
using AiAgent.Core;
using AiAgent.Repositories;
using AiTeam.Tasks;

namespace AiAgent.Tests;

public sealed class BuilderCoverageTests
{
    private static WorkflowLabels Labels(string? pickup = "p") => new("Builder", new Dictionary<string, string>
    {
        ["PickupLabel"] = pickup ?? "", ["FailureLabel"] = "f", ["AnalyzedLabel"] = "a", ["IgnoredLabel"] = "i"
    });

    private static IntegrationSettings Settings(string token = " tok ")
    {
        var settings = new IntegrationSettings();
        settings.GitHub.GitHubRepositoryToken = token;
        settings.GitHub.AgentGitHubToken = "agent";
        return settings;
    }

    [Fact]
    public void SettingsLoadTrimsTokenAndReadsLabels()
    {
        var loaded = BuilderSettings.Load(Settings(), Labels());

        Assert.Equal("tok", loaded.GitHubRepositoryToken);
        Assert.Equal("agent", loaded.AgentGitHubToken);
        Assert.Equal(TaskFlowSteps.Selected, loaded.SelectedStatus);
        Assert.Equal("p", loaded.PickupLabel);
        Assert.Equal("i", loaded.IgnoredLabel);
    }

    [Fact]
    public void SettingsLoadRejectsMissingTokenAndBadLabels()
    {
        Assert.Throws<InvalidOperationException>(() => BuilderSettings.Load(Settings(" "), Labels()));
        Assert.Throws<InvalidOperationException>(() => BuilderSettings.Load(Settings(), Labels("has space")));
        Assert.Throws<InvalidOperationException>(() => BuilderSettings.Load(Settings(), Labels(null)));
    }

    [Fact]
    public async Task TaskTrackerMapsAndDelegatesToTheStore()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Selected, "keep");
        store.Add("DFAI-2", TaskFlowSteps.Selected);
        store.Link("DFAI-2", "DFAI-1");
        using var tracker = new BuilderTaskTracker(store);

        var found = await tracker.FindWorkAsync(TaskQuery.ForProject("DFAI"), CancellationToken.None);
        Assert.Equal(2, found.Count);
        var issue = await tracker.GetIssueAsync("DFAI-1", CancellationToken.None);
        Assert.Equal("DFAI-1", issue.Key);
        Assert.Contains("keep", issue.Labels);
        Assert.Contains(issue.Blockers, blocker => blocker.Key == "DFAI-2");
        Assert.Null(issue.ParentKey);

        await tracker.AddLabelAsync("DFAI-1", "new", CancellationToken.None);
        Assert.Contains("new", (await tracker.GetIssueAsync("DFAI-1", CancellationToken.None)).Labels);
        await tracker.RemoveLabelAsync("DFAI-1", "new", CancellationToken.None);
        Assert.DoesNotContain("new", (await tracker.GetIssueAsync("DFAI-1", CancellationToken.None)).Labels);

        await tracker.AddCommentAsync("DFAI-1", "hello", CancellationToken.None);
        Assert.Contains(await tracker.GetCommentsAsync("DFAI-1", CancellationToken.None), c => c.Contains("hello"));

        await tracker.TransitionToAsync("DFAI-1", TaskFlowSteps.InProgress, CancellationToken.None);
        Assert.Equal(TaskFlowSteps.InProgress, (await tracker.GetIssueAsync("DFAI-1", CancellationToken.None)).StatusName);
    }

    [Fact]
    public void ResultCommentDescribesPlanSource()
    {
        var withoutPlan = PromptBuilder.BuildResultComment("done", "delivered", null);
        Assert.Contains("custom JQL mode", withoutPlan);

        var plan = new AgentPlan(1, 1, "DFAI-1", "p", true, "hash123", "2026-01-01");
        var withPlan = PromptBuilder.BuildResultComment("done", "delivered", plan);
        Assert.Contains("hash123", withPlan);
        Assert.Contains("Source task updated: `2026-01-01`", withPlan);

        var noUpdate = PromptBuilder.BuildResultComment("done", "delivered", plan with { SourceUpdated = " " });
        Assert.DoesNotContain("Source task updated", noUpdate);
    }
}
