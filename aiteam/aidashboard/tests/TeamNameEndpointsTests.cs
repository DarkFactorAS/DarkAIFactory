using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Tasks;
using AiTeam.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class TeamNameEndpointsTests
{
    private const string Token = TestAuthHandler.Token;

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

    private sealed class FakeStore : ITeamNameStore
    {
        public List<string> Saved { get; } = [];
        public bool Fail { get; set; }

        public void Save(string teamName)
        {
            if (Fail) throw new InvalidOperationException("secret");
            Saved.Add(teamName);
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeStore Store, IntegrationSettings Settings)> StartAsync()
    {
        var store = new FakeStore();
        var settings = new IntegrationSettings();
        settings.Dashboard.TeamName = "old";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ITeamNameStore>(store);
        builder.Services.AddSingleton<IAiLabelsStore>(new NoopLabelsStore());
        builder.Services.AddSingleton<IStatusOrderStore>(new NoopStatusOrderStore());
        builder.Services.AddSingleton<IActiveStatusesStore>(new NoopStatusesStore());
        builder.Services.AddSingleton<ICardLabelsStore>(new NoopCardLabelsStore());
        builder.Services.AddSingleton(settings);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        DashboardSettingsEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, store, settings);
    }

    private static HttpRequestMessage Put(string? token, object body)
    {
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/team-name")
        {
            Content = JsonContent.Create(body)
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsConfiguredName()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/team-name");
        Assert.Equal("old", json.GetProperty("teamName").GetString());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, new { teamName = "a" }));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutRejectsInvalidInput()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        foreach (var name in new[] { new string('x', 101), "bad\u0001name", "line\nbreak" })
        {
            var response = await client.SendAsync(Put(Token, new { teamName = name }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var missing = await client.SendAsync(Put(Token, new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Empty(store.Saved);
        Assert.Equal("old", settings.Dashboard.TeamName);
    }

    [Fact]
    public async Task PutTrimsSavesAndUpdatesLiveSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(Token, new { teamName = "  Alpha  " }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Alpha", store.Saved.Single());
        Assert.Equal("Alpha", settings.Dashboard.TeamName);
    }

    [Fact]
    public async Task PutAcceptsMaxLengthAndEmpty()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var max = new string('x', 100);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Put(Token, new { teamName = max }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Put(Token, new { teamName = "  " }))).StatusCode);
        Assert.Equal([max, ""], store.Saved);
        Assert.Equal("", settings.Dashboard.TeamName);
    }

    [Fact]
    public async Task PutReturns500WhenStoreFailsAndKeepsSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        store.Fail = true;
        var response = await client.SendAsync(Put(Token, new { teamName = "a" }));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
        Assert.Equal("old", settings.Dashboard.TeamName);
    }
}
