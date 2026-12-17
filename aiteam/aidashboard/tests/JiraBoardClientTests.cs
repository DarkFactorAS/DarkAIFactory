using System.Net;
using System.Text;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Jira;
using AiTeam.Configuration;
using Microsoft.Extensions.Configuration;

namespace AiDashboard.Tests;

public sealed class JiraBoardClientTests
{
    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static JiraConnectionSettings Settings() =>
        new() { BaseUrl = "https://example.atlassian.net/", Email = "a@b.c", ApiToken = "tok" };

    private static (JiraBoardClient Client, FakeHandler Handler) Create(HttpStatusCode status, string body)
    {
        var handler = new FakeHandler(status, body);
        return (new JiraBoardClient(Settings(), new HttpClient(handler)), handler);
    }

    [Fact]
    public void Constructor_rejects_unconfigured_jira() =>
        Assert.Throws<InvalidOperationException>(() => new JiraBoardClient(new JiraConnectionSettings(), new HttpClient()));

    [Fact]
    public async Task Disabled_client_returns_nothing()
    {
        var client = new DisabledJiraBoardClient();
        Assert.Empty(await client.GetOpenIssuesAsync(["A"], 5, default));
        Assert.Null(await client.GetIssueAsync("A-1", default));
    }

    [Fact]
    public void Jql_quotes_and_escapes_keys() =>
        Assert.Contains("\"A\\\"B\\\\\"", JiraBoardClient.BuildOpenIssuesJql(["A\"B\\"]));

    [Fact]
    public async Task GetOpenIssues_with_no_projects_makes_no_call()
    {
        var (client, handler) = Create(HttpStatusCode.OK, "{}");
        Assert.Empty(await client.GetOpenIssuesAsync([], 5, default));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetOpenIssues_parses_issues_and_skips_invalid()
    {
        var json = """
            {"issues":[
              {"key":"DW-1","fields":{"summary":"S","status":{"name":"To Do"},"issuetype":{"name":"Task"},"project":{"key":"DW"},"updated":"2026-01-02T03:04:05.000+0000"}},
              {"key":"XY-2","fields":{"summary":"T"}},
              {"key":"","fields":{}},
              {"key":"DW-3"}]}
            """;
        var (client, handler) = Create(HttpStatusCode.OK, json);

        var issues = await client.GetOpenIssuesAsync(["DW"], 10, default);

        Assert.Equal(2, issues.Count);
        Assert.Equal("DW", issues[0].ProjectKey);
        Assert.Equal("To Do", issues[0].Status);
        Assert.NotNull(issues[0].Updated);
        Assert.Equal("XY", issues[1].ProjectKey);
        Assert.Null(issues[1].Updated);
        Assert.Contains("maxResults=10", handler.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task GetOpenIssues_without_issues_array_is_empty()
    {
        var (client, _) = Create(HttpStatusCode.OK, "{}");
        Assert.Empty(await client.GetOpenIssuesAsync(["DW"], 10, default));
    }

    [Fact]
    public async Task GetOpenIssues_throws_on_error_status()
    {
        var (client, _) = Create(HttpStatusCode.InternalServerError, "{}");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetOpenIssuesAsync(["DW"], 10, default));
    }

    [Fact]
    public async Task GetIssue_returns_null_on_404()
    {
        var (client, _) = Create(HttpStatusCode.NotFound, "{}");
        Assert.Null(await client.GetIssueAsync("DW-9", default));
    }

    [Fact]
    public async Task GetIssue_throws_on_error_status()
    {
        var (client, _) = Create(HttpStatusCode.Unauthorized, "{}");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetIssueAsync("DW-9", default));
    }

    [Fact]
    public async Task GetIssue_converts_adf_description_to_text()
    {
        var json = """
            {"key":"DW-1","fields":{"summary":"S","description":{"type":"doc","content":[
              {"type":"paragraph","content":[{"type":"text","text":"Hello"},{"type":"hardBreak"},{"type":"text","text":"World"}]},
              {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"Item"}]}]}]}
            ]}}}
            """;
        var (client, _) = Create(HttpStatusCode.OK, json);

        var issue = await client.GetIssueAsync("DW-1", default);

        Assert.Equal("Hello\nWorld\nItem", issue!.Description);
    }

    [Fact]
    public void AdfToText_passes_strings_through_and_ignores_non_objects()
    {
        using var s = JsonDocument.Parse("\"plain\"");
        Assert.Equal("plain", JiraBoardClient.AdfToText(s.RootElement));
        using var n = JsonDocument.Parse("null");
        Assert.Equal("", JiraBoardClient.AdfToText(n.RootElement));
    }

    [Fact]
    public void AutoPauseOptions_uses_defaults()
    {
        var o = AutoPauseOptions.From(new ConfigurationBuilder().Build());
        Assert.Equal(new AutoPauseOptions(true, 90, 60, 1), o);
    }

    [Fact]
    public void AutoPauseOptions_reads_values_and_enforces_minimum_interval()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AutoPause:Enabled"] = "false",
            ["AutoPause:PauseAtPercent"] = " 75.5 ",
            ["AutoPause:IntervalSeconds"] = "3",
            ["AutoPause:ResumeFallbackHours"] = "x",
        }).Build();

        Assert.Equal(new AutoPauseOptions(false, 75.5, 10, 1), AutoPauseOptions.From(config));
    }
}
