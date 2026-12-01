using AiDashboard.Tasks;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class JiraWontFixEndpointTests
{
    private sealed class FakeClient(bool failTransition = false) : IJiraLabelClient
    {
        public List<string> Calls { get; } = [];

        public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
        {
            Calls.Add($"label:{issueKey}:{label}");
            return Task.CompletedTask;
        }

        public Task ClearLabelsAsync(string issueKey, CancellationToken cancellationToken)
        {
            Calls.Add("clear");
            return Task.CompletedTask;
        }

        public Task TransitionToStatusAsync(string issueKey, string statusName, CancellationToken cancellationToken)
        {
            if (failTransition) throw new HttpRequestException("boom");
            Calls.Add($"transition:{issueKey}:{statusName}");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeComments(bool fail = false) : IJiraCommentClient
    {
        public List<string> Added { get; } = [];

        public Task<IReadOnlyList<JiraCommentDto>> GetLatestCommentsAsync(
            string issueKey, int count, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<JiraCommentDto>>([]);

        public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken)
        {
            if (fail) throw new HttpRequestException("comment boom");
            Added.Add(text);
            return Task.CompletedTask;
        }
    }

    private sealed class ActiveTasks(params string[] labels) : IActiveAiTaskService
    {
        public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ActiveAiTask>>([new("DFAI-1", "Task", "Active", "", labels)]);
    }

    private sealed class Labels : IApprovalLabelSource
    {
        public ApprovalLabels Get() => new("a", "b", "merge-req", "ready", "failed");
    }

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    private static Task<IResult> Run(FakeClient client, ActiveTasks tasks, string key = "DFAI-1", FakeComments? comments = null)
    {
        var settings = new IntegrationSettings();
        settings.Jira.JiraDoneStatus = "Closed";
        return JiraWontFixEndpoint.HandleAsync(
            client, comments ?? new FakeComments(), tasks, new Labels(), settings, key, CancellationToken.None);
    }

    [Fact]
    public async Task InvalidKeyReturns400()
    {
        var client = new FakeClient();
        Assert.Equal(400, Status(await Run(client, new ActiveTasks("failed"), "../x")));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task InactiveIssueReturns403()
    {
        var client = new FakeClient();
        Assert.Equal(403, Status(await Run(client, new ActiveTasks("failed"), "DFAI-2")));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task NoFailureLabelReturns409()
    {
        var client = new FakeClient();
        Assert.Equal(409, Status(await Run(client, new ActiveTasks("other"))));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task SuccessAddsLabelThenTransitionsToDone()
    {
        var client = new FakeClient();
        var comments = new FakeComments();
        Assert.Equal(200, Status(await Run(client, new ActiveTasks("failed"), "DFAI-1", comments)));
        Assert.Equal(["label:DFAI-1:aiagent-wontfix", "transition:DFAI-1:Closed"], client.Calls);
        Assert.Single(comments.Added);
    }

    [Fact]
    public async Task TransitionFailureReturns502()
    {
        var client = new FakeClient(failTransition: true);
        Assert.Equal(502, Status(await Run(client, new ActiveTasks("failed"))));
    }

    [Fact]
    public async Task CommentFailureStillReturns200()
    {
        var client = new FakeClient();
        Assert.Equal(200, Status(await Run(client, new ActiveTasks("failed"), "DFAI-1", new FakeComments(fail: true))));
    }

    [Fact]
    public void FindTransitionIdPrefersTargetThenName()
    {
        const string json = """
            {"transitions":[{"id":"1","name":"Done","to":{"name":"Review"}},{"id":"2","name":"Finish","to":{"name":"done"}}]}
            """;
        Assert.Equal("2", JiraLabelClient.FindTransitionId(json, "Done"));
        Assert.Equal("1", JiraLabelClient.FindTransitionId(json.Replace("\"done\"", "\"x\""), "Done"));
        Assert.Null(JiraLabelClient.FindTransitionId(json, "Nope"));
    }
}
