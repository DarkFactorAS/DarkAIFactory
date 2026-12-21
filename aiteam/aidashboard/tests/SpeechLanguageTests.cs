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

public sealed class SpeechLanguageTests
{
    private sealed class FakeStore : ISpeechLanguageStore
    {
        public bool Throw { get; set; }
        public List<string> Saved { get; } = [];
        public void Save(string language)
        {
            if (Throw) throw new InvalidOperationException("boom");
            Saved.Add(language);
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeStore Store, IntegrationSettings Settings)> StartAsync()
    {
        var store = new FakeStore();
        var settings = new IntegrationSettings();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ISpeechLanguageStore>(store);
        builder.Services.AddMissingNoopStores();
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
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/speech-language")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsDefault()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/speech-language");
        Assert.Equal("nb-NO", json.GetProperty("speechLanguage").GetString());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, """{"speechLanguage":"en-US"}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("en-us")]
    [InlineData(" EN-US ")]
    public async Task PutSavesCanonicalValueAndUpdatesSettings(string input)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, $$"""{"speechLanguage":"{{input}}"}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("en-US", json.GetProperty("speechLanguage").GetString());
        Assert.Equal("en-US", store.Saved.Single());
        Assert.Equal("en-US", settings.Dashboard.SpeechLanguage);
    }

    [Theory]
    [InlineData("""{"speechLanguage":"sv-SE"}""")]
    [InlineData("""{"speechLanguage":""}""")]
    [InlineData("""{"speechLanguage":null}""")]
    [InlineData("""{}""")]
    [InlineData("""{"speechLanguage":5}""")]
    public async Task PutRejectsInvalidValues(string body)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("speechLanguage must be one of: nb-NO, en-US.", json.GetProperty("error").GetString());
        Assert.Empty(store.Saved);
        Assert.Equal("nb-NO", settings.Dashboard.SpeechLanguage);
    }

    [Fact]
    public async Task PutReturns500AndKeepsSettingsWhenStoreThrows()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        store.Throw = true;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"speechLanguage":"en-US"}"""));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("nb-NO", settings.Dashboard.SpeechLanguage);
    }
}
