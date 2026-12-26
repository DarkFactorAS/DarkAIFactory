using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Usage;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

[Collection("CopilotQuotaStatic")]
public sealed class UsageMeasureEndpointsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 30, 0, DateTimeKind.Utc);

    private sealed class FakeProbes : IProbeRequestRepository
    {
        public List<string?> Requests { get; } = [];

        public ProbeRequestView RequestClaude(string? requestedBy)
        {
            Requests.Add(requestedBy);
            return new ProbeRequestView(7, "pending", null, Now, null);
        }

        public ProbeRequestView? Get(long id) => id == 7 ? new ProbeRequestView(7, "done", null, Now, Now.AddSeconds(5)) : null;
    }

    private sealed class FakeUsageService : IUsageService
    {
        public bool? Forced;

        public Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false)
        {
            Forced = forceRefresh;
            return Task.FromResult<IReadOnlyList<ProviderUsage>>([new ProviderUsage("Claude", [], null)]);
        }
    }

    private sealed class FakeProviders(bool claudeDisabled) : ILlmProviderRepository
    {
        public IReadOnlyList<LlmProviderItem> List() => [new("claude", false, claudeDisabled, Now), new("copilot", false, false, Now)];
        public LlmProviderItem? Find(string provider) => null;
        public LlmProviderItem? SetPaused(string provider, bool paused) => null;
        public LlmProviderItem? SetDisabled(string provider, bool disabled) => null;
        public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt) => null;
        public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil) => null;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"quota_snapshots\":{\"premium_interactions\":{\"entitlement\":300,\"remaining\":150}}}")
            });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeProbes Probes, FakeUsageService Usage)> StartAsync(bool claudeDisabled = false)
    {
        var probes = new FakeProbes();
        var usage = new FakeUsageService();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IProbeRequestRepository>(probes);
        builder.Services.AddSingleton<IUsageService>(usage);
        builder.Services.AddSingleton<ILlmProviderRepository>(new FakeProviders(claudeDisabled));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        UsageEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, probes, usage);
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, bool auth)
    {
        var message = new HttpRequestMessage(method, url);
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    [Fact]
    public async Task Endpoints_RequireLogin_ExceptGetUsage()
    {
        var (app, client, probes, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(HttpMethod.Post, "/api/usage/measure", false))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Request(HttpMethod.Get, "/api/usage/measure/1", false))).StatusCode);
        Assert.Empty(probes.Requests);
    }

    [Fact]
    public async Task Measure_LoggedIn_ReturnsUsageAndPendingProbe()
    {
        var (app, client, probes, usage) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Request(HttpMethod.Post, "/api/usage/measure", true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, json.GetProperty("usage").GetArrayLength());
        var probe = json.GetProperty("claudeProbe");
        Assert.Equal("pending", probe.GetProperty("status").GetString());
        Assert.Equal(7, probe.GetProperty("id").GetInt64());
        Assert.Equal("2026-12-11T12:30:00.000Z", probe.GetProperty("requestedAt").GetString());
        Assert.Equal(["test-user"], probes.Requests);
        Assert.True(usage.Forced);
    }

    [Fact]
    public async Task Measure_ClaudeDisabled_HasNoProbe()
    {
        var (app, client, probes, _) = await StartAsync(claudeDisabled: true);
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Request(HttpMethod.Post, "/api/usage/measure", true));
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(JsonValueKind.Null, json.GetProperty("claudeProbe").ValueKind);
        Assert.Empty(probes.Requests);
    }

    [Fact]
    public async Task GetProbe_KnownAndUnknownId()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var ok = await client.SendAsync(Request(HttpMethod.Get, "/api/usage/measure/7", true));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("\"done\"", await ok.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Request(HttpMethod.Get, "/api/usage/measure/99", true))).StatusCode);
    }

    private static (CopilotQuotaSource Source, CountingHandler Handler) Source()
    {
        CopilotQuotaSource.ResetForTests();
        var settings = new IntegrationSettings();
        settings.GitHub.AgentGitHubToken = "token";
        var handler = new CountingHandler();
        return (new CopilotQuotaSource(settings, new Factory(handler)), handler);
    }

    [Fact]
    public async Task Quota_ForcedAfter30Seconds_CallsGitHubAgain()
    {
        var (source, handler) = Source();
        var now = Now;
        CopilotQuotaSource.UtcNow = () => now;
        await source.GetAsync(CancellationToken.None);
        now = Now.AddSeconds(31);
        await source.GetAsync(CancellationToken.None, forceRefresh: true);
        Assert.Equal(2, handler.Calls);
        CopilotQuotaSource.ResetForTests();
    }

    [Fact]
    public async Task Quota_ForcedWithin30Seconds_UsesCache()
    {
        var (source, handler) = Source();
        var now = Now;
        CopilotQuotaSource.UtcNow = () => now;
        var first = await source.GetAsync(CancellationToken.None);
        now = Now.AddSeconds(10);
        var second = await source.GetAsync(CancellationToken.None, forceRefresh: true);
        Assert.Equal(1, handler.Calls);
        Assert.Same(first, second);
        CopilotQuotaSource.ResetForTests();
    }

    [Fact]
    public async Task Quota_NotForcedWithin5Minutes_UsesCache()
    {
        var (source, handler) = Source();
        var now = Now;
        CopilotQuotaSource.UtcNow = () => now;
        await source.GetAsync(CancellationToken.None);
        now = Now.AddMinutes(4);
        await source.GetAsync(CancellationToken.None);
        Assert.Equal(1, handler.Calls);
        CopilotQuotaSource.ResetForTests();
    }
}
