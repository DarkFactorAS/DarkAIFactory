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

public sealed class WaitingAlertMinutesTests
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

    private sealed class FakeStore : IWaitingAlertMinutesStore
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
        builder.Services.AddSingleton<IWaitingAlertMinutesStore>(store);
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
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/settings/waiting-alert-minutes")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task GetReturnsDefaultOf60()
    {
        var (app, client, _, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/waiting-alert-minutes");
        Assert.Equal(60, json.GetProperty("waitingAlertMinutes").GetInt32());
    }

    [Fact]
    public async Task PutWithoutTokenIsUnauthorized()
    {
        var (app, client, store, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(null, """{"waitingAlertMinutes":30}"""));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task PutSavesValidValueAndUpdatesLiveSetting()
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, """{"waitingAlertMinutes":90}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(90, store.Saved.Single());
        Assert.Equal(90, settings.Dashboard.WaitingAlertMinutes);
    }

    [Theory]
    [InlineData("""{"waitingAlertMinutes":0}""")]
    [InlineData("""{"waitingAlertMinutes":-5}""")]
    [InlineData("""{}""")]
    [InlineData("""{"waitingAlertMinutes":"abc"}""")]
    public async Task PutRejectsInvalidValues(string body)
    {
        var (app, client, store, settings) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Put(TestAuthHandler.Token, body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(store.Saved);
        Assert.Equal(60, settings.Dashboard.WaitingAlertMinutes);
    }

    [Fact]
    public void RepositoryDefaultsTo60WhenAbsentOrInvalid()
    {
        Assert.Equal(60, new IntegrationSettings().Dashboard.WaitingAlertMinutes);
        Assert.Equal(60, IntegrationSettingsRepository.ParseWaitingAlertMinutes(""));
        Assert.Equal(60, IntegrationSettingsRepository.ParseWaitingAlertMinutes("abc"));
        Assert.Equal(60, IntegrationSettingsRepository.ParseWaitingAlertMinutes("0"));
        Assert.Equal(60, IntegrationSettingsRepository.ParseWaitingAlertMinutes("-3"));
        Assert.Equal(15, IntegrationSettingsRepository.ParseWaitingAlertMinutes(" 15 "));
    }

    [Fact]
    public void RepositoryLoadReadsStoredValueAndDefaultsWhenMissing()
    {
        Assert.Equal(60, Load(null).Dashboard.WaitingAlertMinutes);
        Assert.Equal(45, Load("45").Dashboard.WaitingAlertMinutes);
    }

    [Fact]
    public void RepositorySavesValidValue()
    {
        var database = new FakeDatabase();
        new IntegrationSettingsRepository(database).SaveDashboardWaitingAlertMinutes(120);
        var update = database.Commands.First();
        Assert.StartsWith("UPDATE `settings`", update.CommandText);
        Assert.Equal("120", update.Values["@value"]);
        Assert.Equal("Dashboard.WaitingAlertMinutes", update.Values["@name"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RepositoryRejectsValuesBelowOne(int minutes)
    {
        var database = new FakeDatabase();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationSettingsRepository(database).SaveDashboardWaitingAlertMinutes(minutes));
        Assert.Empty(database.Commands);
    }

    private static IntegrationSettings Load(string? waitingAlertMinutes)
    {
        var rows = new List<(string, string, string)> { ("shared", "GitHub.AgentGitHubToken", "t") };
        if (waitingAlertMinutes is not null) rows.Add(("aidashboard", "Dashboard.WaitingAlertMinutes", waitingAlertMinutes));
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
