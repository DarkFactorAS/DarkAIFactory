using System.Net;
using System.Text;
using System.Text.Json;
using AiAgent.Capabilities.Jira;
using AiAgent.Core;

namespace AiAgent.Tests;

[Collection("LogRedactor")]
public sealed class JiraClientTests : IDisposable
{
    public JiraClientTests() => LogRedactor.ResetForTests();

    public void Dispose() => LogRedactor.ResetForTests();

    private sealed class FakeHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.PathAndQuery, body));
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static JiraClient Client(FakeHandler handler, string task = "Task", string sub = "Sub-task") =>
        new(new JiraCapabilityConfig(new Uri("https://example.atlassian.net"), "me@example.com", "tok", task, sub), handler);

    [Fact]
    public async Task CreateIssueSendsTaskTypeAndReturnsKey()
    {
        var handler = new FakeHandler((_, _) => Json("""{"key":"DFAI-9"}"""));
        using var client = Client(handler);

        var key = await client.CreateIssueAsync("DFAI", "Title", "Line1\nLine2\n\nPara", ["a", "b"], null, CancellationToken.None);

        Assert.Equal("DFAI-9", key);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/rest/api/3/issue", request.Path);
        using var body = JsonDocument.Parse(request.Body!);
        var fields = body.RootElement.GetProperty("fields");
        Assert.Equal("Task", fields.GetProperty("issuetype").GetProperty("name").GetString());
        Assert.Equal("DFAI", fields.GetProperty("project").GetProperty("key").GetString());
        Assert.False(fields.TryGetProperty("parent", out _));
        Assert.Equal(2, fields.GetProperty("labels").GetArrayLength());
        Assert.Equal(2, fields.GetProperty("description").GetProperty("content").GetArrayLength());
    }

    [Fact]
    public async Task CreateIssueWithParentUsesSubtaskType()
    {
        var handler = new FakeHandler((_, _) => Json("""{"key":"DFAI-10"}"""));
        using var client = Client(handler);

        await client.CreateIssueAsync("DFAI", "T", "d", [], "DFAI-1", CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        var fields = body.RootElement.GetProperty("fields");
        Assert.Equal("Sub-task", fields.GetProperty("issuetype").GetProperty("name").GetString());
        Assert.Equal("DFAI-1", fields.GetProperty("parent").GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"key":""}""")]
    [InlineData("""{"key":5}""")]
    public async Task CreateIssueWithoutKeyThrows(string response)
    {
        using var client = Client(new FakeHandler((_, _) => Json(response)));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.CreateIssueAsync("DFAI", "T", "d", [], null, CancellationToken.None));
    }

    [Fact]
    public async Task CreateIssueThrowsOnHttpError()
    {
        using var client = Client(new FakeHandler((_, _) => Json("{}", HttpStatusCode.BadRequest)));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.CreateIssueAsync("DFAI", "T", "d", [], null, CancellationToken.None));
    }

    [Fact]
    public async Task CreateIssueErrorIncludesJiraFieldErrors()
    {
        using var client = Client(new FakeHandler((_, _) => Json(
            """{"errorMessages":[],"errors":{"labels":"The label 'a b' contains spaces"}}""", HttpStatusCode.BadRequest)));

        var exception = await Assert.ThrowsAsync<JiraRequestException>(() =>
            client.CreateIssueAsync("DW", "T", "d", [], null, CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("create", exception.Operation);
        Assert.Contains("create", exception.Message);
        Assert.Contains("DW", exception.Message);
        Assert.Contains("labels: The label 'a b' contains spaces", exception.Message);
    }

    [Fact]
    public async Task UpdateIssueErrorIncludesErrorMessages()
    {
        using var client = Client(new FakeHandler((_, _) => Json(
            """{"errorMessages":["Field 'x' cannot be set"]}""", HttpStatusCode.BadRequest)));

        var exception = await Assert.ThrowsAsync<JiraRequestException>(() =>
            client.UpdateIssueAsync("DW-5", "t", "d", [], CancellationToken.None));

        Assert.Contains("update", exception.Message);
        Assert.Contains("DW-5", exception.Message);
        Assert.Contains("Field 'x' cannot be set", exception.Message);
    }

    [Fact]
    public async Task NonJsonErrorBodyIsUsedRaw()
    {
        using var client = Client(new FakeHandler((_, _) => Json("<html>bad gateway</html>", HttpStatusCode.BadGateway)));

        var exception = await Assert.ThrowsAsync<JiraRequestException>(() =>
            client.CreateIssueAsync("DW", "T", "d", [], null, CancellationToken.None));

        Assert.Equal("<html>bad gateway</html>", exception.Details);
    }

    [Fact]
    public async Task LongErrorBodyIsTruncated()
    {
        using var client = Client(new FakeHandler((_, _) => Json(new string('x', 6000), HttpStatusCode.BadRequest)));

        var exception = await Assert.ThrowsAsync<JiraRequestException>(() =>
            client.CreateIssueAsync("DW", "T", "d", [], null, CancellationToken.None));

        Assert.InRange(exception.Details.Length, 1, 1025);
    }

    [Fact]
    public async Task ErrorBodyIsRedacted()
    {
        const string token = "super-secret-token-123";
        var handler = new FakeHandler((_, _) => Json("oops " + token, HttpStatusCode.BadRequest));
        using var client = new JiraClient(
            new JiraCapabilityConfig(new Uri("https://example.atlassian.net"), "me@example.com", token, "Task", "Sub-task"),
            handler);

        var exception = await Assert.ThrowsAsync<JiraRequestException>(() =>
            client.CreateIssueAsync("DW", "T", "d", [], null, CancellationToken.None));

        Assert.DoesNotContain(token, exception.Message);
    }

    [Fact]
    public async Task UpdateIssuePutsFieldsWithEscapedKey()
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var client = Client(handler);

        await client.UpdateIssueAsync("DFAI 1", "New", "Body\r\nmore", ["x"], CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/rest/api/3/issue/DFAI%201", request.Path);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("New", body.RootElement.GetProperty("fields").GetProperty("summary").GetString());
    }

    [Fact]
    public async Task CreateIssueSanitizesLabelsAndSummary()
    {
        var handler = new FakeHandler((_, _) => Json("""{"key":"DFAI-1"}"""));
        using var client = Client(handler);

        await client.CreateIssueAsync("DFAI", "Line1\nLine2", "d",
            ["needs review", "  a  b  ", "needs-review", "", "ok"], null, CancellationToken.None);
        await client.CreateIssueAsync("DFAI", new string('x', 300), "d", [], null, CancellationToken.None);

        using var first = JsonDocument.Parse(handler.Requests[0].Body!);
        var fields = first.RootElement.GetProperty("fields");
        Assert.Equal("Line1 Line2", fields.GetProperty("summary").GetString());
        Assert.Equal(["needs-review", "a-b", "ok"],
            fields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()!).ToArray());
        using var second = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal(255, second.RootElement.GetProperty("fields").GetProperty("summary").GetString()!.Length);
    }

    [Fact]
    public async Task UpdateIssueSanitizesAndTruncates()
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var client = Client(handler);

        await client.UpdateIssueAsync("DFAI-1", "A\r\nB", new string('y', 40000), ["x y", "x y"], CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        var fields = body.RootElement.GetProperty("fields");
        Assert.Equal("A B", fields.GetProperty("summary").GetString());
        Assert.Equal(["x-y"], fields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()!).ToArray());
        var text = string.Concat(fields.GetProperty("description").GetProperty("content").EnumerateArray()
            .SelectMany(p => p.GetProperty("content").EnumerateArray())
            .Select(n => n.TryGetProperty("text", out var t) ? t.GetString() : "\n"));
        Assert.True(text.Length <= 32000);
        Assert.EndsWith("…(truncated)", text);
    }

    [Fact]
    public async Task UpdateIssueThrowsOnHttpError()
    {
        using var client = Client(new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.UpdateIssueAsync("DFAI-1", "t", "d", [], CancellationToken.None));
    }

    [Fact]
    public async Task GetLabelsTrimsAndDeduplicates()
    {
        var handler = new FakeHandler((_, _) => Json("""{"fields":{"labels":["a"," b ","a"]}}"""));
        using var client = Client(handler);

        var labels = await client.GetLabelsAsync("DFAI-1", CancellationToken.None);

        Assert.Equal(["a", "b"], labels);
        Assert.Equal("/rest/api/3/issue/DFAI-1?fields=labels", handler.Requests[0].Path);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"fields":5}""")]
    [InlineData("""{"fields":{}}""")]
    [InlineData("""{"fields":{"labels":"x"}}""")]
    [InlineData("""{"fields":{"labels":[1]}}""")]
    [InlineData("""{"fields":{"labels":[" "]}}""")]
    public async Task GetLabelsRejectsInvalidResponses(string response)
    {
        using var client = Client(new FakeHandler((_, _) => Json(response)));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetLabelsAsync("DFAI-1", CancellationToken.None));
    }

    [Fact]
    public async Task AddCommentPostsAdfBody()
    {
        var handler = new FakeHandler((_, _) => Json("{}", HttpStatusCode.Created));
        using var client = Client(handler);

        await client.AddCommentAsync("DFAI-1", "hello", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/rest/api/3/issue/DFAI-1/comment", request.Path);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("doc", body.RootElement.GetProperty("body").GetProperty("type").GetString());
    }

    private const string Transitions = """
        {"transitions":[
          {"id":"11","name":"Start","to":{"name":"In Progress"}},
          {"id":"21","name":"Done","to":{"name":"Finished"}}]}
        """;

    private static FakeHandler TransitionHandler(string currentStatus = "Backlog") => new((request, _) =>
        request.Method == HttpMethod.Get && request.RequestUri!.Query.Contains("fields=status")
            ? Json("{\"fields\":{\"status\":{\"name\":\"" + currentStatus + "\"}}}")
            : request.Method == HttpMethod.Get ? Json(Transitions) : new HttpResponseMessage(HttpStatusCode.NoContent));

    [Fact]
    public async Task TransitionPrefersDestinationStatusMatch()
    {
        var handler = TransitionHandler();
        using var client = Client(handler);

        await client.TransitionToAsync("DFAI-1", "in progress", CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
        Assert.Contains("\"11\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task TransitionFallsBackToTransitionName()
    {
        var handler = TransitionHandler();
        using var client = Client(handler);

        await client.TransitionToAsync("DFAI-1", "Done", CancellationToken.None);

        Assert.Contains("\"21\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task TransitionIsNoOpWhenAlreadyInTargetStatus()
    {
        var handler = TransitionHandler("Review");
        using var client = Client(handler);

        await client.TransitionToAsync("DFAI-1", "review", CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task TransitionThrowsListingAvailableTransitions()
    {
        using var client = Client(TransitionHandler());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.TransitionToAsync("DFAI-1", "Nowhere", CancellationToken.None));

        Assert.Contains("In Progress, Finished", exception.Message);
    }

    [Fact]
    public async Task TransitionReportsNoneWhenNoTransitionsAndStatusMissing()
    {
        var handler = new FakeHandler((request, _) => Json(request.RequestUri!.Query.Contains("fields=status") ? "{}" : "{}"));
        using var client = Client(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.TransitionToAsync("DFAI-1", "Done", CancellationToken.None));

        Assert.Contains("none", exception.Message);
    }

    [Fact]
    public async Task TransitionThrowsWhenPostFails()
    {
        var handler = new FakeHandler((request, _) => request.Method == HttpMethod.Get
            ? Json(Transitions)
            : new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var client = Client(handler);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            client.TransitionToAsync("DFAI-1", "In Progress", CancellationToken.None));
    }

    [Fact]
    public void CreateAdfDocumentSplitsParagraphsAndLines()
    {
        var doc = JiraClient.CreateAdfDocument("a\r\nb\n\nc\n");

        var paragraphs = doc["content"]!.AsArray();
        Assert.Equal(2, paragraphs.Count);
        Assert.Equal("hardBreak", paragraphs[0]!["content"]![1]!["type"]!.GetValue<string>());
    }
}
