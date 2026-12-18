using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Logs;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class LogEndpointsTests
{
    private sealed class FakeRepository : ILogRepository
    {
        public LogQuery? Last { get; private set; }
        public bool Throw { get; set; }

        public Task<(IReadOnlyList<LogEntryView> Items, int Total)> QueryAsync(LogQuery query, CancellationToken cancellationToken)
        {
            if (Throw) throw new InvalidOperationException("secret detail");
            Last = query;
            IReadOnlyList<LogEntryView> items = [new(7, new DateTime(2026, 1, 2, 3, 4, 5), 1, "INFO", "Grp", "Hello")];
            return Task.FromResult((items, 42));
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeRepository Repo)> StartAsync()
    {
        var repo = new FakeRepository();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ILogRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        LogEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, repo);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, bool auth = true)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return await client.SendAsync(message);
    }

    [Theory]
    [InlineData("/api/logs")]
    [InlineData("/api/logs/levels")]
    public async Task WithoutLoginIsUnauthorized(string url)
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(client, url, false)).StatusCode);
    }

    [Fact]
    public async Task DefaultsArePageOneAndSize50()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/logs")).StatusCode);
        Assert.Equal(1, repo.Last!.Page);
        Assert.Equal(50, repo.Last.PageSize);
        Assert.Null(repo.Last.Id);
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("500", 200)]
    public async Task PageSizeIsClamped(string size, int expected)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, $"/api/logs?pageSize={size}")).StatusCode);
        Assert.Equal(expected, repo.Last!.PageSize);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=abc")]
    [InlineData("pageSize=abc")]
    [InlineData("id=abc")]
    [InlineData("loglevel=x")]
    [InlineData("createdFrom=nope")]
    [InlineData("createdFrom=2026-02-01T00:00&createdTo=2026-01-01T00:00")]
    public async Task InvalidInputIsBadRequest(string query)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await GetAsync(client, "/api/logs?" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(repo.Last);
    }

    [Fact]
    public async Task FiltersArePassedTrimmedAndParsed()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await GetAsync(client,
            "/api/logs?page=2&id=%205%20&loglevel=3&groupname=%20Grp%20&message=%20hi%20" +
            "&createdFrom=2026-01-01T10:30&createdTo=2026-01-02%2011:12:13");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var q = repo.Last!;
        Assert.Equal(2, q.Page);
        Assert.Equal(5, q.Id);
        Assert.Equal(3, q.LogLevel);
        Assert.Equal("Grp", q.GroupName);
        Assert.Equal("hi", q.Message);
        Assert.Equal(new DateTime(2026, 1, 1, 10, 30, 0), q.CreatedFrom);
        Assert.Equal(new DateTime(2026, 1, 2, 11, 12, 13), q.CreatedTo);
    }

    [Fact]
    public async Task ResponseHasExpectedShape()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await (await GetAsync(client, "/api/logs")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(42, json.GetProperty("total").GetInt32());
        Assert.Equal(1, json.GetProperty("page").GetInt32());
        Assert.Equal(50, json.GetProperty("pageSize").GetInt32());
        var item = json.GetProperty("items")[0];
        Assert.Equal(7, item.GetProperty("id").GetInt64());
        Assert.Equal("2026-01-02T03:04:05", item.GetProperty("created").GetString());
        Assert.Equal(1, item.GetProperty("logLevel").GetInt32());
        Assert.Equal("INFO", item.GetProperty("levelName").GetString());
        Assert.Equal("Grp", item.GetProperty("groupName").GetString());
        Assert.Equal("Hello", item.GetProperty("message").GetString());
    }

    [Fact]
    public async Task LevelsListsAllDfLogLevels()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await (await GetAsync(client, "/api/logs/levels")).Content.ReadFromJsonAsync<JsonElement>();
        var expected = Enum.GetValues<DFCommonLib.Logger.DFLogLevel>();
        Assert.Equal(expected.Length, json.GetArrayLength());
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal((int)expected[i], json[i].GetProperty("value").GetInt32());
            Assert.Equal(expected[i].ToString(), json[i].GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task RepositoryFailureGivesGeneric500()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Throw = true;
        var response = await GetAsync(client, "/api/logs");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Loading logs failed.", body);
        Assert.DoesNotContain("secret", body);
    }

    [Fact]
    public void EscapeLikeEscapesBackslashPercentAndUnderscore() =>
        Assert.Equal(@"50\%\_a\\b", LogRepository.EscapeLike(@"50%_a\b"));
}
