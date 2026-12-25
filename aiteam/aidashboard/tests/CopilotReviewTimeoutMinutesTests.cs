using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Tasks;
using AiTeam.Configuration;
using DFCommonLib.DataAccess;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class CopilotReviewTimeoutMinutesTests
{
    private sealed class NoopStatusOrderStore : IStatusOrderStore
    {
        public void Save(IReadOnlyList<string> statuses) { }
    }

    private sealed class NoopLabelsStore : IAiLabelsStore
    {
        public void Save(IReadOnlyList<string> labels) { }
    }

    private sealed class NoopStatusesStore : IActiveStatusesStore
    {
        public void Save(IReadOnlyList<string> statuses) { }
    }

    private sealed class NoopCardLabelsStore : ICardLabelsStore
    {
        public void Save(IReadOnlyList<string> labels) { }
    }

    private sealed class NoopTeamNameStore : ITeamNameStore
    {
        public void Save(string teamName) { }
    }

    private sealed class FakeStore : ICopilotReviewTimeoutMinutesStore
    {
        public List<int> Saved { get; } = [];
        public bool Throw { get; set; }
        public void Save(int minutes)
        {
            if (Throw) throw new InvalidOperationException("boom");
            Saved.Add(minutes);
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeStore Store, IntegrationSettings Settings)> StartAsync(bool throwOnSave = false)
    {
        var store = new FakeStore { Throw = throwOnSave };
        var settings = new IntegrationSettings();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ICopilotReviewTimeoutMinutesStore>(store);
        builder.Services.AddSingleton<IAiLabelsStore>(new NoopLabelsStore());
        builder.Services.AddSingleton<IStatusOrderStore>(new NoopStatusOrderStore());
        builder.Services.AddSingleton<IActiveStatusesStore>(new NoopStatusesStore());
        builder.Services.AddSingleton<ICardLabelsStore>(new NoopCardLabelsStore());
        builder.Services.AddSingleton<ITeamNameStore>(new NoopTeamNameStore());
        builder.Services.AddSingleton(settings);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        DashboardSettingsEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, store, settings);
    }

    private static HttpRequestMessage Put(string? token, string json)
    {
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/copilot-review-timeout-minutes")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsDefaultOf15()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/copilot-review-timeout-minutes");
        Assert.Equal(15, json.GetProperty("copilotReviewTimeoutMinutes").GetInt32());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, """{"copilotReviewTimeoutMinutes":30}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public async Task PutSavesValidValueAndUpdatesLiveSetting(int minutes)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, $"{{\"copilotReviewTimeoutMinutes\":{minutes}}}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(minutes, store.Saved.Single());
        Assert.Equal(minutes, settings.GitHub.CopilotReviewTimeoutMinutes);
    }

    [Theory]
    [InlineData("""{"copilotReviewTimeoutMinutes":-1}""")]
    [InlineData("""{}""")]
    [InlineData("""{"copilotReviewTimeoutMinutes":"abc"}""")]
    public async Task PutRejectsInvalidValues(string body)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Saved);
        Assert.Equal(15, settings.GitHub.CopilotReviewTimeoutMinutes);
    }

    [Fact]
    public async Task PutReturns500WhenStoreThrowsAndKeepsLiveSetting()
    {
        var (app, client, _, settings) = await StartAsync(throwOnSave: true);
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"copilotReviewTimeoutMinutes":30}"""));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(15, settings.GitHub.CopilotReviewTimeoutMinutes);
    }
}
