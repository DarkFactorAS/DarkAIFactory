using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class LlmProviderEndpointsTests
{
    private sealed class FakeRepository : ILlmProviderRepository
    {
        public List<LlmProviderItem> Rows { get; } =
        [
            new("Claude", false, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            new("Copilot", false, false, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        ];

        public IReadOnlyList<LlmProviderItem> List() => Rows.ToList();
        public LlmProviderItem? Find(string provider) => Rows.FirstOrDefault(r => r.Provider == provider);

        public LlmProviderItem? SetPaused(string provider, bool paused)
        {
            var i = Rows.FindIndex(r => r.Provider == provider);
            if (i < 0) return null;
            Rows[i] = Rows[i] with { Paused = paused, UpdatedAt = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc) };
            return Rows[i];
        }

        public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt)
        {
            var i = Rows.FindIndex(r => r.Provider == provider);
            if (i < 0) return null;
            Rows[i] = Rows[i] with { AutoPaused = true, AutoPauseReason = reason, AutoPauseResetsAt = resetsAt, AutoPauseSuppressedUntil = null };
            return Rows[i];
        }

        public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil)
        {
            var i = Rows.FindIndex(r => r.Provider == provider);
            if (i < 0) return null;
            Rows[i] = Rows[i] with { AutoPaused = false, AutoPauseSuppressedUntil = suppressedUntil };
            return Rows[i];
        }

        public LlmProviderItem? SetDisabled(string provider, bool disabled)
        {
            var i = Rows.FindIndex(r => r.Provider == provider);
            if (i < 0) return null;
            Rows[i] = Rows[i] with { Disabled = disabled, UpdatedAt = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc) };
            return Rows[i];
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
        builder.Services.AddSingleton<ILlmProviderRepository>(repo);
        builder.Services.AddSingleton(new AutoPauseOptions(true, 90, 60, 1));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        LlmProviderEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, repo);
    }

    private static HttpRequestMessage Send(HttpMethod method, string url, string? rawBody = null, bool auth = true)
    {
        var message = new HttpRequestMessage(method, url);
        if (rawBody is not null) message.Content = new StringContent(rawBody, Encoding.UTF8, "application/json");
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    [Theory]
    [InlineData("GET", "/api/llm-providers")]
    [InlineData("PUT", "/api/llm-providers/Claude")]
    public async Task EndpointsRequireLogin(string method, string url)
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, "{\"paused\":true}", auth: false));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AutoResume_RequiresLogin()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-providers/Claude/auto-resume", auth: false));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AutoResume_UnknownProvider_Returns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-providers/Gemini/auto-resume"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task AutoResume_FutureResetsAt_SuppressesUntilReset()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var resets = DateTime.UtcNow.AddHours(3);
        repo.SetAutoPaused("Claude", "limit", resets);
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-providers/claude/auto-resume"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("auto_paused").GetBoolean());
        Assert.Equal(resets, repo.Rows[0].AutoPauseSuppressedUntil);
        Assert.False(repo.Rows[0].Paused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoResume_NoOrPastResetsAt_SuppressesForFallback(bool past)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.SetAutoPaused("Claude", "limit", past ? DateTime.UtcNow.AddMinutes(-5) : null);
        var before = DateTime.UtcNow;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-providers/Claude/auto-resume"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var until = repo.Rows[0].AutoPauseSuppressedUntil!.Value;
        Assert.InRange(until, before.AddHours(1), DateTime.UtcNow.AddHours(1));
    }

    [Fact]
    public async Task ListReturnsProviders()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Get, "/api/llm-providers"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, json.GetArrayLength());
        Assert.Equal("Claude", json[0].GetProperty("provider").GetString());
        Assert.False(json[0].GetProperty("paused").GetBoolean());
        Assert.True(json[0].TryGetProperty("updated_at", out _));
    }

    [Fact]
    public async Task PutUpdatesAndReturnsProvider()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Copilot", "{\"paused\":true}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Copilot", json.GetProperty("provider").GetString());
        Assert.True(json.GetProperty("paused").GetBoolean());
        Assert.Equal(2026, json.GetProperty("updated_at").GetDateTime().Year);
        Assert.True(repo.Rows[1].Paused);
        Assert.False(repo.Rows[0].Paused);
    }

    [Fact]
    public async Task UnknownProviderReturns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Gemini", "{\"paused\":true}"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"paused\":null,\"disabled\":null}")]
    [InlineData("{\"paused\":\"yes\"}")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task MissingOrInvalidBodyReturns400(string body)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Claude", body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(repo.Rows[0].Paused);
    }

    [Fact]
    public async Task DisabledOnlyLeavesPausedUnchanged()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.SetPaused("Claude", true);
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Claude", "{\"disabled\":true}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("disabled").GetBoolean());
        Assert.True(json.GetProperty("paused").GetBoolean());
    }

    [Fact]
    public async Task PausedOnlyLeavesDisabledUnchanged()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.SetDisabled("Claude", true);
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Claude", "{\"paused\":true}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("paused").GetBoolean());
        Assert.True(json.GetProperty("disabled").GetBoolean());
    }

    [Fact]
    public async Task BothFieldsAreApplied()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-providers/Copilot", "{\"paused\":true,\"disabled\":true}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(repo.Rows[1].Paused);
        Assert.True(repo.Rows[1].Disabled);
    }

    [Fact]
    public async Task ListIncludesDisabled()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.SetDisabled("Copilot", true);
        var response = await client.SendAsync(Send(HttpMethod.Get, "/api/llm-providers"));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json[0].GetProperty("disabled").GetBoolean());
        Assert.True(json[1].GetProperty("disabled").GetBoolean());
    }

    [Fact]
    public async Task DisabledListIsPublicAndOnlyNames()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.SetDisabled("Copilot", true);
        var response = await client.SendAsync(Send(HttpMethod.Get, "/api/llm-providers/disabled", auth: false));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<string[]>();
        Assert.Equal(["Copilot"], json);
    }
}
