using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AiDashboard.Shutdown;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class SystemShutdownEndpointsTests
{
    private static readonly DateTime Requested = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Unspecified);

    private sealed class FakeRepository : ISystemShutdownRepository
    {
        public SystemShutdownView? Latest { get; set; }
        public List<AgentInstanceView> Instances { get; } = [];
        public SystemPauseView? Pause { get; set; }
        public bool Throw { get; set; }
        public string? RequestedBy { get; private set; }

        public SystemShutdownView? GetLatest() => Throw ? throw new InvalidOperationException("db secret") : Latest;

        public IReadOnlyList<AgentInstanceView> GetLiveInstances() => Instances;

        public SystemPauseView? GetLatestPause() => Pause;

        public SystemPauseView? Resume(string? resumedBy)
        {
            if (Throw) throw new InvalidOperationException("db secret");
            if (Pause is not { ResumedAt: null } p) return null;
            if (Latest is { State: "requested" } l) Latest = l with { State = "restarted", RestartedAt = Requested.AddHours(2) };
            return Pause = p with { ResumedAt = Requested.AddHours(1), ResumedBy = resumedBy };
        }

        public SystemShutdownView? Request(string? requestedBy)
        {
            if (Throw) throw new InvalidOperationException("db secret");
            RequestedBy = requestedBy;
            if (Latest is { State: "requested" } || Pause is { ResumedAt: null }) return null;
            Pause = new SystemPauseView(1, Requested, requestedBy, null, null);
            return Latest = new SystemShutdownView(1, Requested, requestedBy, "requested", null);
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
        builder.Services.AddSingleton<ISystemShutdownRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        SystemShutdownEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, repo);
    }

    private static HttpRequestMessage Post(bool auth)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/system/shutdown");
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task GetWithoutRowsReturnsNullShutdown()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.GetAsync("/api/system/shutdown");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await Json(response);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("shutdown").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("pause").ValueKind);
        Assert.False(json.GetProperty("agentsPaused").GetBoolean());
        Assert.False(json.TryGetProperty("agentsStopped", out _));
    }

    [Fact]
    public async Task GetReportsPauseAndAgentsPaused()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Latest = new SystemShutdownView(1, Requested, "bob", "requested", null);
        repo.Pause = new SystemPauseView(1, Requested, "bob", null, null);
        repo.Instances.Add(new AgentInstanceView("a1", Requested.AddMinutes(-10), Requested.AddSeconds(5), "Paused"));
        repo.Instances.Add(new AgentInstanceView("a2", Requested.AddMinutes(-10), Requested.AddSeconds(5), "ShuttingDown"));

        var json = await Json(await client.GetAsync("/api/system/shutdown"));
        Assert.False(json.TryGetProperty("agentsStopped", out _));
        Assert.False(json.GetProperty("agentsPaused").GetBoolean());
        var pause = json.GetProperty("pause");
        Assert.Equal("2026-01-01T12:00:00.000Z", pause.GetProperty("pausedAt").GetString());
        Assert.Equal("bob", pause.GetProperty("pausedBy").GetString());
        Assert.Equal(JsonValueKind.Null, pause.GetProperty("resumedAt").ValueKind);

        repo.Instances.RemoveAt(1);
        json = await Json(await client.GetAsync("/api/system/shutdown"));
        Assert.True(json.GetProperty("agentsPaused").GetBoolean());

        repo.Instances.Clear();
        json = await Json(await client.GetAsync("/api/system/shutdown"));
        Assert.True(json.GetProperty("agentsPaused").GetBoolean());

        repo.Pause = repo.Pause with { ResumedAt = Requested.AddHours(1), ResumedBy = "bob" };
        json = await Json(await client.GetAsync("/api/system/shutdown"));
        Assert.False(json.GetProperty("agentsPaused").GetBoolean());
    }

    private static HttpRequestMessage ResumePost(bool auth)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "/api/system/resume");
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    [Fact]
    public async Task ResumeWithoutLoginIsUnauthorized()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(ResumePost(false))).StatusCode);
    }

    [Fact]
    public async Task ResumeWhenNotPausedIsConflict()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(ResumePost(true));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Agents are not paused.", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task ResumeWhenPausedReturnsResumedPause()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        await client.SendAsync(Post(true));
        var response = await client.SendAsync(ResumePost(true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await Json(response);
        Assert.Equal("test-user", json.GetProperty("resumedBy").GetString());
        Assert.NotNull(json.GetProperty("resumedAt").GetString());
        Assert.Equal("restarted", repo.Latest!.State);
    }

    [Fact]
    public async Task PostWithoutLoginIsUnauthorized()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Post(false));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(repo.Latest);
    }

    [Fact]
    public async Task PostWithLoginCreatesShutdownForUser()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Post(true));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("test-user", repo.RequestedBy);
        Assert.Equal("requested", (await Json(response)).GetProperty("state").GetString());
        Assert.NotNull(repo.Pause);
    }

    [Fact]
    public async Task PostWhileRequestedIsConflict()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Pause = new SystemPauseView(1, Requested, "bob", null, null);
        var response = await client.SendAsync(Post(true));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Agents are already paused.", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task RepositoryExceptionIsGeneric500()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Throw = true;
        var get = await client.GetAsync("/api/system/shutdown");
        Assert.Equal(HttpStatusCode.InternalServerError, get.StatusCode);
        var body = await get.Content.ReadAsStringAsync();
        Assert.Contains("Unable to read the shutdown state.", body);
        Assert.DoesNotContain("db secret", body);

        var post = await client.SendAsync(Post(true));
        Assert.Equal(HttpStatusCode.InternalServerError, post.StatusCode);
        Assert.Contains("Unable to request a shutdown.", await post.Content.ReadAsStringAsync());
    }
}
