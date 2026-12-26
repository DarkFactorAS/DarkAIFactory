using System.Data;
using AiTeam.Configuration;
using DFCommonLib.DataAccess;

namespace AiDashboard.Tests;

public sealed class CopilotReviewTimeoutSettingTests
{
    [Fact]
    public void DefaultIsFifteen()
    {
        Assert.Equal(15, new IntegrationSettings().GitHub.CopilotReviewTimeoutMinutes);
    }

    [Fact]
    public void ParseFallsBackToDefaultAndKeepsZero()
    {
        Assert.Equal(15, IntegrationSettingsRepository.ParseCopilotReviewTimeoutMinutes(""));
        Assert.Equal(15, IntegrationSettingsRepository.ParseCopilotReviewTimeoutMinutes("abc"));
        Assert.Equal(15, IntegrationSettingsRepository.ParseCopilotReviewTimeoutMinutes("-3"));
        Assert.Equal(0, IntegrationSettingsRepository.ParseCopilotReviewTimeoutMinutes("0"));
        Assert.Equal(20, IntegrationSettingsRepository.ParseCopilotReviewTimeoutMinutes(" 20 "));
    }

    [Fact]
    public void LoadReadsSharedValueAndDefaultsWhenMissing()
    {
        Assert.Equal(15, Load(null).GitHub.CopilotReviewTimeoutMinutes);
        Assert.Equal(45, Load("45").GitHub.CopilotReviewTimeoutMinutes);
    }

    [Fact]
    public void SaveWritesSharedRow()
    {
        var database = new FakeDatabase();
        new IntegrationSettingsRepository(database).SaveCopilotReviewTimeoutMinutes(30);
        var update = database.Commands.First();
        Assert.StartsWith("UPDATE `settings`", update.CommandText);
        Assert.Equal("30", update.Values["@value"]);
        Assert.Equal("GitHub.CopilotReviewTimeoutMinutes", update.Values["@name"]);
        Assert.Contains("`client` = 'shared'", update.CommandText);
    }

    [Fact]
    public void SaveAllowsZero()
    {
        var database = new FakeDatabase();
        new IntegrationSettingsRepository(database).SaveCopilotReviewTimeoutMinutes(0);
        Assert.Equal("0", database.Commands.First().Values["@value"]);
    }

    [Fact]
    public void SaveRejectsNegative()
    {
        var database = new FakeDatabase();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new IntegrationSettingsRepository(database).SaveCopilotReviewTimeoutMinutes(-1));
        Assert.Empty(database.Commands);
    }

    private static IntegrationSettings Load(string? value)
    {
        var rows = new List<(string, string, string)> { ("shared", "GitHub.AgentGitHubToken", "t") };
        if (value is not null) rows.Add(("shared", "GitHub.CopilotReviewTimeoutMinutes", value));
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
