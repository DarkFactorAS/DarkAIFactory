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

public sealed class StuckTaskMinutesTests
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

    private sealed class FakeStore : IStuckTaskMinutesStore
    {
        public List<int> Saved { get; } = [];
        public void Save(int minutes) => Saved.Add(minutes);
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
        builder.Services.AddSingleton<IStuckTaskMinutesStore>(store);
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
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/stuck-task-minutes")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsDefaultOf10()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/stuck-task-minutes");
        Assert.Equal(10, json.GetProperty("stuckTaskMinutes").GetInt32());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, """{"stuckTaskMinutes":30}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutSavesValidValueAndUpdatesLiveSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"stuckTaskMinutes":90}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(90, store.Saved.Single());
        Assert.Equal(90, settings.Dashboard.StuckTaskMinutes);
    }

    [Theory]
    [InlineData("""{"stuckTaskMinutes":0}""")]
    [InlineData("""{"stuckTaskMinutes":-5}""")]
    [InlineData("""{}""")]
    [InlineData("""{"stuckTaskMinutes":"abc"}""")]
    public async Task PutRejectsInvalidValues(string body)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Saved);
        Assert.Equal(10, settings.Dashboard.StuckTaskMinutes);
    }

    [Fact]
    public void RepositoryDefaultsTo10WhenAbsentOrInvalid()
    {
        Assert.Equal(10, new IntegrationSettings().Dashboard.StuckTaskMinutes);
        Assert.Equal(10, IntegrationSettingsRepository.ParseStuckTaskMinutes(""));
        Assert.Equal(10, IntegrationSettingsRepository.ParseStuckTaskMinutes("abc"));
        Assert.Equal(10, IntegrationSettingsRepository.ParseStuckTaskMinutes("0"));
        Assert.Equal(10, IntegrationSettingsRepository.ParseStuckTaskMinutes("-3"));
        Assert.Equal(15, IntegrationSettingsRepository.ParseStuckTaskMinutes(" 15 "));
    }

    [Fact]
    public void RepositoryLoadReadsStoredValueAndDefaultsWhenMissing()
    {
        Assert.Equal(10, Load(null).Dashboard.StuckTaskMinutes);
        Assert.Equal(45, Load("45").Dashboard.StuckTaskMinutes);
    }

    [Fact]
    public void RepositorySavesValidValue()
    {
        var database = new FakeDatabase();
        new IntegrationSettingsRepository(database).SaveDashboardStuckTaskMinutes(120);
        var update = database.Commands.First();
        Assert.StartsWith("UPDATE `settings`", update.CommandText);
        Assert.Equal("120", update.Values["@value"]);
        Assert.Equal("Dashboard.StuckTaskMinutes", update.Values["@name"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RepositoryRejectsValuesBelowOne(int minutes)
    {
        var database = new FakeDatabase();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationSettingsRepository(database).SaveDashboardStuckTaskMinutes(minutes));
        Assert.Empty(database.Commands);
    }

    private static IntegrationSettings Load(string? stuckTaskMinutes)
    {
        var rows = new List<(string, string, string)> { ("shared", "GitHub.AgentGitHubToken", "t") };
        if (stuckTaskMinutes is not null) rows.Add(("aidashboard", "Dashboard.StuckTaskMinutes", stuckTaskMinutes));
        return new IntegrationSettingsRepository(new FakeDatabase { Rows = rows }).Load("aidashboard");
    }

    private sealed class FakeDatabase : IDbConnectionFactory
    {
        public List<(string, string, string)> Rows { get; init; } = [];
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
        public int ExecuteNonQuery() => 1;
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
