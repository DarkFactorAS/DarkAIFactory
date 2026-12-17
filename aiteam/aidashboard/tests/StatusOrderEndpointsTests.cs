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

public sealed class StatusOrderEndpointsTests
{
    private const string Token = TestAuthHandler.Token;

    private sealed class NoopLabelsStore : IAiLabelsStore
    {
        public void Save(IReadOnlyList<string> labels) { }
    }

    private sealed class FakeStore : IStatusOrderStore
    {
        public List<IReadOnlyList<string>> Saved { get; } = [];
        public bool Fail { get; set; }

        public void Save(IReadOnlyList<string> statuses)
        {
            if (Fail) throw new InvalidOperationException("secret");
            Saved.Add(statuses);
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeStore Store, IntegrationSettings Settings)> StartAsync()
    {
        var store = new FakeStore();
        var settings = new IntegrationSettings();
        settings.Dashboard.StatusOrder = ["Old"];
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IStatusOrderStore>(store);
        builder.Services.AddSingleton<IAiLabelsStore>(new NoopLabelsStore());
        builder.Services.AddSingleton(settings);
        builder.Services.AddMissingNoopStores();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        DashboardSettingsEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, store, settings);
    }

    private static HttpRequestMessage Put(string? token, object body)
    {
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/status-order")
        {
            Content = JsonContent.Create(body)
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsConfiguredStatuses()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/status-order");
        Assert.Equal("Old", json.GetProperty("statuses")[0].GetString());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, new { statuses = new[] { "A" } }));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutRejectsInvalidInput()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var tooMany = Enumerable.Range(0, 51).Select(i => $"S{i}").ToArray();
        foreach (var statuses in new[] { tooMany, ["a,b"], [new string('x', 256)], ["A", " a "] })
        {
            var response = await client.SendAsync(Put(Token, new { statuses }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutNormalizesSavesAndUpdatesLiveSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(Token, new { statuses = new[] { " In Progress ", "", "Review" } }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["In Progress", "Review"], store.Saved.Single());
        Assert.Equal(["In Progress", "Review"], settings.Dashboard.StatusOrder);
    }

    [Fact]
    public async Task PutReturns500WhenStoreFailsAndKeepsSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        store.Fail = true;
        var response = await client.SendAsync(Put(Token, new { statuses = new[] { "A" } }));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
        Assert.Equal(["Old"], settings.Dashboard.StatusOrder);
    }

    [Fact]
    public async Task PutNullBodyIsBadRequest()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(Token, new { statuses = (string[]?)null }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutAllowsFiftyEntriesAndEmptyListResets()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var fifty = Enumerable.Range(0, 50).Select(i => $"S{i}").ToArray();
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Put(Token, new { statuses = fifty }))).StatusCode);
        Assert.Equal(50, settings.Dashboard.StatusOrder.Count);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Put(Token, new { statuses = Array.Empty<string>() }))).StatusCode);
        Assert.Empty(settings.Dashboard.StatusOrder);
        Assert.Empty(store.Saved.Last());
    }
}
