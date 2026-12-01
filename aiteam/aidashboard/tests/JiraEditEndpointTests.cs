using AiDashboard.Tasks;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class JiraEditEndpointTests
{
    private sealed class FakeClient(bool fail = false) : IJiraIssueEditClient
    {
        public List<(string Key, string Summary, string Description)> Calls { get; } = [];

        public Task UpdateSummaryAndDescriptionAsync(
            string issueKey, string summary, string description, CancellationToken cancellationToken)
        {
            if (fail) throw new HttpRequestException("boom");
            Calls.Add((issueKey, summary, description));
            return Task.CompletedTask;
        }
    }

    private sealed class ActiveTasks(string key = "DFAI-1") : IActiveAiTaskService
    {
        public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ActiveAiTask>>([new(key, "Task", "Active", "", [])]);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
        }
    }

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    private static Task<IResult> Run(FakeClient client, string key, string? summary, string? description) =>
        JiraEditEndpoint.HandleAsync(client, new ActiveTasks(), key, new JiraEditRequest(summary, description),
            CancellationToken.None);

    [Fact]
    public async Task UpdatesTrimmedValues()
    {
        var client = new FakeClient();
        var result = await Run(client, "DFAI-1", " Title ", " body ");
        Assert.Equal(200, Status(result));
        Assert.Equal(("DFAI-1", "Title", "body"), Assert.Single(client.Calls));
    }

    [Fact]
    public async Task AllowsEmptyDescription()
    {
        var client = new FakeClient();
        Assert.Equal(200, Status(await Run(client, "DFAI-1", "T", null)));
        Assert.Equal("", Assert.Single(client.Calls).Description);
    }

    [Theory]
    [InlineData("bad key", "T", "d")]
    [InlineData("../x", "T", "d")]
    [InlineData("DFAI-1", null, "d")]
    [InlineData("DFAI-1", "  ", "d")]
    [InlineData("DFAI-1", "line1\nline2", "d")]
    [InlineData("DFAI-1", "line1\rline2", "d")]
    public async Task RejectsInvalidInput(string key, string? summary, string? description)
    {
        var client = new FakeClient();
        Assert.Equal(400, Status(await Run(client, key, summary, description)));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task RejectsTooLongSummaryAndDescription()
    {
        var client = new FakeClient();
        Assert.Equal(400, Status(await Run(client, "DFAI-1", new string('a', 256), "d")));
        Assert.Equal(400, Status(await Run(client, "DFAI-1", "T", new string('a', 32768))));
        Assert.Equal(200, Status(await Run(client, "DFAI-1", new string('a', 255), new string('a', 32767))));
        Assert.Single(client.Calls);
    }

    [Fact]
    public async Task NullRequestIsRejected() =>
        Assert.Equal(400, Status(await JiraEditEndpoint.HandleAsync(
            new FakeClient(), new ActiveTasks(), "DFAI-1", null, CancellationToken.None)));

    [Fact]
    public async Task InactiveTaskReturns403WithoutJiraCall()
    {
        var client = new FakeClient();
        var result = await JiraEditEndpoint.HandleAsync(
            client, new ActiveTasks("DFAI-1"), "DFAI-2", new JiraEditRequest("T", "d"), CancellationToken.None);
        Assert.Equal(403, Status(result));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task JiraFailureReturns502() =>
        Assert.Equal(502, Status(await Run(new FakeClient(fail: true), "DFAI-1", "T", "d")));

    [Fact]
    public async Task SendsExactPutBodyAndEscapesKey()
    {
        var handler = new CapturingHandler();
        var settings = new IntegrationSettings();
        settings.Jira.JiraBaseUrl = "https://example.atlassian.net";
        var client = new JiraIssueEditClient(settings, new HttpClient(handler));

        await client.UpdateSummaryAndDescriptionAsync("DFAI-1", "New title", "a\n\nb", CancellationToken.None);

        Assert.Equal(HttpMethod.Put, handler.Request!.Method);
        Assert.Equal("/rest/api/3/issue/DFAI-1", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal(
            """{"fields":{"summary":"New title","description":{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"a"}]},{"type":"paragraph","content":[]},{"type":"paragraph","content":[{"type":"text","text":"b"}]}]}}}""",
            handler.Body);

        await client.UpdateSummaryAndDescriptionAsync("A/B?-1", "T", "d", CancellationToken.None);
        Assert.Contains("A%2FB%3F-1", handler.Request.RequestUri!.AbsoluteUri);
    }
}
