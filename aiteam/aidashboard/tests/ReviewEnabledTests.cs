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

public sealed class ReviewEnabledTests
{
    private sealed class FakeStore : IReviewEnabledStore
    {
        public List<bool> Saved { get; } = [];
        public bool Throw { get; set; }
        public void Save(bool enabled)
        {
            if (Throw) throw new InvalidOperationException("boom");
            Saved.Add(enabled);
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
        builder.Services.AddSingleton<IReviewEnabledStore>(store);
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
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/review-enabled")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsTrueByDefault()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/review-enabled");
        Assert.True(json.GetProperty("reviewEnabled").GetBoolean());
    }

    [Fact]
    public async Task PutFalseThenGetReturnsFalseAndPutTrueRestores()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"reviewEnabled":false}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/review-enabled");
        Assert.False(json.GetProperty("reviewEnabled").GetBoolean());
        Assert.False(settings.GitHub.ReviewEnabled);

        response = await client.SendAsync(Put(TestAuthHandler.Token, """{"reviewEnabled":true}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        json = await client.GetFromJsonAsync<JsonElement>("/api/settings/review-enabled");
        Assert.True(json.GetProperty("reviewEnabled").GetBoolean());
        Assert.Equal([false, true], store.Saved);
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, """{"reviewEnabled":false}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("""{}""")]
    [InlineData("""{"reviewEnabled":null}""")]
    [InlineData("""{"reviewEnabled":"abc"}""")]
    [InlineData("""{"reviewEnabled":5}""")]
    public async Task PutRejectsInvalidBodies(string body)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Saved);
        Assert.True(settings.GitHub.ReviewEnabled);
    }

    [Fact]
    public async Task StoreFailureReturns500AndKeepsValue()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        store.Throw = true;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"reviewEnabled":false}"""));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(settings.GitHub.ReviewEnabled);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("true", true)]
    [InlineData(" TRUE ", true)]
    [InlineData("abc", true)]
    [InlineData("false", false)]
    [InlineData(" False ", false)]
    public void ParseReviewEnabled(string value, bool expected) =>
        Assert.Equal(expected, IntegrationSettingsRepository.ParseReviewEnabled(value));

    [Fact]
    public void LoadReadsSharedRowAndDefaultsToTrueWhenMissing()
    {
        Assert.True(Load(null).GitHub.ReviewEnabled);
        Assert.False(Load("false").GitHub.ReviewEnabled);
    }

    [Fact]
    public void SaveSharedReviewEnabledUpdatesSharedRow()
    {
        var database = new FakeDatabase();
        new IntegrationSettingsRepository(database).SaveSharedReviewEnabled(false);
        var update = Assert.Single(database.Commands);
        Assert.StartsWith("UPDATE `settings`", update.CommandText);
        Assert.Contains("`client` = 'shared'", update.CommandText);
        Assert.Equal("GitHub.ReviewEnabled", update.Values["@name"]);
        Assert.Equal("false", update.Values["@value"]);
    }

    [Fact]
    public void SaveSharedReviewEnabledInsertsWhenNoRowUpdated()
    {
        var database = new FakeDatabase { UpdatedRows = 0 };
        new IntegrationSettingsRepository(database).SaveSharedReviewEnabled(true);
        Assert.Equal(2, database.Commands.Count);
        var insert = database.Commands[1];
        Assert.StartsWith("INSERT INTO `settings`", insert.CommandText);
        Assert.Contains("'shared'", insert.CommandText);
        Assert.Equal("GitHub.ReviewEnabled", insert.Values["@name"]);
        Assert.Equal("true", insert.Values["@value"]);
    }

    private static IntegrationSettings Load(string? reviewEnabled)
    {
        var rows = new List<(string, string, string)> { ("shared", "GitHub.AgentGitHubToken", "t") };
        if (reviewEnabled is not null) rows.Add(("shared", "GitHub.ReviewEnabled", reviewEnabled));
        return new IntegrationSettingsRepository(new FakeDatabase { Rows = rows }).Load("aidashboard");
    }

    private sealed class FakeDatabase : IDbConnectionFactory
    {
        public List<(string, string, string)> Rows { get; init; } = [];
        public int UpdatedRows { get; init; } = 1;
        public List<FakeCommand> Commands { get; } = [];
        public IDbConnection CreateConnection() => throw new NotSupportedException();
        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new FakeCommand(this, commandText);
            Commands.Add(command);
            return command;
        }
        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);
    }

    private sealed class FakeCommand(FakeDatabase database, string commandText) : IBluDbCommand
    {
        public string CommandText { get; set; } = commandText;
        public bool BindByName { get; set; }
        public int ArrayBindCount { get; set; }
        public CommandType CommandType { get; set; }
        public IDataParameterCollection Parameters => throw new NotSupportedException();
        public void Prepare() => throw new NotSupportedException();
        public Dictionary<string, object> Values { get; } = [];
        public int ExecuteNonQuery() => database.UpdatedRows;
        public IDataReader ExecuteReader()
        {
            var table = new DataTable();
            table.Columns.Add("client", typeof(string));
            table.Columns.Add("name", typeof(string));
            table.Columns.Add("value", typeof(string));
            foreach (var (c, n, v) in database.Rows) table.Rows.Add(c, n, v);
            return table.CreateDataReader();
        }
        public IDataReader ExecuteReader(CommandBehavior behavior) => ExecuteReader();
        public object ExecuteScalar() => 1L;
        public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
        public IDbDataParameter AddParameter(string name, object value) { Values[name] = value; return null!; }
        public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
        public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();
        public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction) =>
            throw new NotSupportedException();
        public void AddClobParameter(string name, object value) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
