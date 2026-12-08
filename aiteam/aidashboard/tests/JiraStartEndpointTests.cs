using AiDashboard.Tasks;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class JiraStartEndpointTests
{
    private sealed class FakeClient(bool failTransition = false) : IJiraLabelClient
    {
        public List<string> Calls { get; } = [];

        public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task ClearLabelsAsync(string issueKey, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task TransitionToStatusAsync(string issueKey, string statusName, CancellationToken cancellationToken)
        {
            if (failTransition) throw new HttpRequestException("boom");
            Calls.Add($"transition:{issueKey}:{statusName}");
            return Task.CompletedTask;
        }
    }

    private sealed class ActiveTasks(string status) : IActiveAiTaskService
    {
        public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ActiveAiTask>>([new("DFAI-1", "Task", status, "", [])]);
    }

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    private static Task<IResult> Run(FakeClient client, ActiveTasks tasks, string key = "DFAI-1")
    {
        var settings = new IntegrationSettings();
        settings.Jira.JiraStatusName = "Selected for Development";
        return JiraStartEndpoint.HandleAsync(client, tasks, settings, key, CancellationToken.None);
    }

    [Fact]
    public async Task InvalidKeyReturns400()
    {
        var client = new FakeClient();
        Assert.Equal(400, Status(await Run(client, new ActiveTasks("Backlog"), "../x")));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task InactiveIssueReturns403()
    {
        var client = new FakeClient();
        Assert.Equal(403, Status(await Run(client, new ActiveTasks("Backlog"), "DFAI-2")));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task NotBacklogReturns409()
    {
        var client = new FakeClient();
        Assert.Equal(409, Status(await Run(client, new ActiveTasks("In Progress"))));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task BacklogTransitionsToConfiguredStatus()
    {
        var client = new FakeClient();
        Assert.Equal(200, Status(await Run(client, new ActiveTasks("backlog"))));
        Assert.Equal(["transition:DFAI-1:Selected for Development"], client.Calls);
    }

    [Fact]
    public async Task TransitionFailureReturns502()
    {
        Assert.Equal(502, Status(await Run(new FakeClient(failTransition: true), new ActiveTasks("Backlog"))));
    }
}
