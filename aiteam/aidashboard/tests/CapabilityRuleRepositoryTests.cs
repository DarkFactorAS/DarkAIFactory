using System.Data;
using AiDashboard.Rules;
using DFCommonLib.DataAccess;

namespace AiDashboard.Tests;

/// <summary>
/// DFCommonLib's AddParameter(string, object) binds a bool as the VARCHAR 'True'/'False', which MariaDB rejects for the
/// BOOLEAN columns of capability_rules and capability_rulesets, so every write that sets `enabled` failed. These
/// tests run the real repository against a capturing factory and require `enabled` to be bound as an int 1 or 0.
/// </summary>
public sealed class CapabilityRuleRepositoryTests
{
    public static TheoryData<bool, int> Values() => new() { { true, 1 }, { false, 0 } };

    private static object EnabledValue(CommandCapture database) =>
        database.Commands.Single(command => command.Values.ContainsKey("@enabled")).Values["@enabled"];

    [Theory]
    [MemberData(nameof(Values))]
    public void SetRuleEnabledBindsAnInt(bool enabled, int expected)
    {
        var database = new CommandCapture();
        Assert.True(new CapabilityRuleRepository(database).SetRuleEnabled(1, enabled));
        var value = EnabledValue(database);
        Assert.IsType<int>(value);
        Assert.Equal(expected, value);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void UpdateBindsAnInt(bool enabled, int expected)
    {
        var database = new CommandCapture();
        new CapabilityRuleRepository(database).Update(1, new CapabilityRuleInput("key", 10, "Text.", enabled));
        var value = EnabledValue(database);
        Assert.IsType<int>(value);
        Assert.Equal(expected, value);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void CreateBindsAnInt(bool enabled, int expected)
    {
        var database = new CommandCapture();
        new CapabilityRuleRepository(database).Create("Review.FixComments", new CapabilityRuleInput("key", 10, "Text.", enabled));
        var value = EnabledValue(database);
        Assert.IsType<int>(value);
        Assert.Equal(expected, value);
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void SetRulesetEnabledBindsAnInt(bool enabled, int expected)
    {
        var database = new CommandCapture();
        Assert.True(new CapabilityRuleRepository(database).SetRulesetEnabled("Review.FixComments", enabled));
        var value = EnabledValue(database);
        Assert.IsType<int>(value);
        Assert.Equal(expected, value);
    }

    [Fact]
    public void NoWriteBindsABool()
    {
        var database = new CommandCapture();
        var repository = new CapabilityRuleRepository(database);
        repository.SetRuleEnabled(1, true);
        repository.Update(1, new CapabilityRuleInput("key", 10, "Text.", false));
        repository.Create("Review.FixComments", new CapabilityRuleInput("key", 10, "Text.", true));
        repository.SetRulesetEnabled("Review.FixComments", false);
        Assert.DoesNotContain(database.Commands.SelectMany(command => command.Values.Values), value => value is bool);
    }

    // Every existence check (COUNT(*)) and id lookup answers 1, so each write path runs to its UPDATE or INSERT.
    private sealed class CommandCapture : IDbConnectionFactory
    {
        public List<Command> Commands { get; } = [];

        public IDbConnection CreateConnection() => throw new NotSupportedException();

        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText);
            Commands.Add(command);
            return command;
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        internal sealed class Command(string commandText) : IBluDbCommand
        {
            public Dictionary<string, object> Values { get; } = [];
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public IDataParameterCollection Parameters => throw new NotSupportedException();
            public int ExecuteNonQuery() => 1;
            public IDataReader ExecuteReader() => throw new NotSupportedException();
            public object ExecuteScalar() => 1L;
            public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
            public void Prepare() => throw new NotSupportedException();
            public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
            public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();

            public IDbDataParameter AddParameter(string name, object value)
            {
                Values[name] = value;
                return null!;
            }

            public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction) =>
                throw new NotSupportedException();

            public void AddClobParameter(string name, object value) => throw new NotSupportedException();
            public void Dispose() { }
        }
    }
}
