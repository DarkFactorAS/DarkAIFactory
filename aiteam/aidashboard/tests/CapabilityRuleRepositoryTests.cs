using System.Data;
using System.Collections;
using AiDashboard.Rules;
using AiTeam.Rules;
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

    [Fact]
    public void CreateUsesConnectionLocalInsertId()
    {
        var database = new CommandCapture { InsertId = 42 };
        var result = new CapabilityRuleRepository(database).Create("Review.FixComments", new("key", 10, "Text.", true));
        Assert.Equal(42, result.Rule!.Id);
        Assert.Contains(database.Commands, command => command.CommandText == "SELECT LAST_INSERT_ID()" && command.Transaction != null);
        Assert.DoesNotContain(database.Commands, command => command.CommandText.Contains("SELECT `id` FROM"));
    }

    [Fact]
    public void CreateRejectsInvalidInsertId()
    {
        var database = new CommandCapture { InsertId = 0 };
        Assert.Throws<InvalidOperationException>(() =>
            new CapabilityRuleRepository(database).Create("Review.FixComments", new("key", 10, "Text.", true)));
    }

    [Fact]
    public void WritesEnforceBudgetIncludingDisabledRulesAndAllowReplacement()
    {
        var database = new CommandCapture();
        database.Rules.Clear();
        database.Rules.Add((1, new string('é', 4000)));
        database.Rules.Add((2, new string('é', 4000)));
        var repository = new CapabilityRuleRepository(database);
        Assert.Equal(RuleWriteStatus.BudgetExceeded, repository.Create("Review.FixComments", new("key", 0, new string('x', 400), false)).Status);
        Assert.Equal(RuleWriteStatus.Ok, repository.Update(1, new("key", 0, "short", true)).Status);
    }

    [Fact]
    public void UpdateChecksThatRuleStillExistsAfterLocking()
    {
        var database = new CommandCapture();
        database.Rules.Clear();
        var result = new CapabilityRuleRepository(database).Update(1, new("key", 0, "text", true));
        Assert.Equal(RuleWriteStatus.NotFound, result.Status);
        Assert.DoesNotContain(database.Commands, command => command.CommandText.StartsWith("UPDATE"));
    }

    [Fact]
    public void BudgetAccountsForMultilineFormattingAndUtf8()
    {
        Assert.Equal(11, CapabilityRuleBudget.PromptBytes("é\nx"));
    }

    private sealed class CommandCapture : IDbConnectionFactory
    {
        public List<Command> Commands { get; } = [];
        public List<(long Id, string Text)> Rules { get; } = [(1, "Text.")];
        public long InsertId { get; set; } = 1;

        public IDbConnection CreateConnection() => new Connection(this);

        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(this, commandText);
            Commands.Add(command);
            return command;
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        private sealed class Connection(CommandCapture capture) : IDbConnection
        {
            public string ConnectionString { get; set; } = "";
            public int ConnectionTimeout => 0;
            public string Database => "";
            public ConnectionState State { get; private set; }
            public IDbTransaction BeginTransaction() => new Transaction(this);
            public IDbTransaction BeginTransaction(IsolationLevel il) => BeginTransaction();
            public void ChangeDatabase(string databaseName) { }
            public void Close() => State = ConnectionState.Closed;
            public IDbCommand CreateCommand()
            {
                var command = new Command(capture, "") { Connection = this };
                capture.Commands.Add(command);
                return command;
            }
            public void Open() => State = ConnectionState.Open;
            public void Dispose() { }
        }

        private sealed class Transaction(IDbConnection connection) : IDbTransaction
        {
            public IDbConnection Connection => connection;
            public IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
            public void Commit() { }
            public void Rollback() { }
            public void Dispose() { }
        }

        internal sealed class Command(CommandCapture capture, string commandText) : IBluDbCommand, IDbCommand
        {
            private readonly Dictionary<string, object> _values = [];
            private readonly ParameterCollection _parameters = new();
            public Dictionary<string, object> Values => _values.Concat(_parameters.Cast<IDbDataParameter>()
                .Select(p => new KeyValuePair<string, object>(p.ParameterName, p.Value))).ToDictionary(p => p.Key, p => p.Value);
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public int CommandTimeout { get; set; }
            public IDbConnection? Connection { get; set; }
            public IDbTransaction? Transaction { get; set; }
            public UpdateRowSource UpdatedRowSource { get; set; }
            public IDataParameterCollection Parameters => _parameters;
            public void Cancel() { }
            public IDbDataParameter CreateParameter() => new Parameter();
            public int ExecuteNonQuery() => 1;
            public IDataReader ExecuteReader()
            {
                var table = new DataTable();
                table.Columns.Add("id", typeof(long));
                table.Columns.Add("rule_text", typeof(string));
                foreach (var (id, text) in capture.Rules) table.Rows.Add(id, text);
                return table.CreateDataReader();
            }
            public IDataReader ExecuteReader(CommandBehavior behavior) => ExecuteReader();
            public object ExecuteScalar() => CommandText.Contains("LAST_INSERT_ID") ? capture.InsertId :
                CommandText.Contains("`ruleset` FROM") || CommandText.Contains("SELECT `name`") ? "Review.FixComments" : 1L;
            public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
            public void Prepare() => throw new NotSupportedException();
            public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
            public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();

            public IDbDataParameter AddParameter(string name, object value)
            {
                _values[name] = value;
                return null!;
            }

            public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction) =>
                throw new NotSupportedException();

            public void AddClobParameter(string name, object value) => throw new NotSupportedException();
            public void Dispose() { }
        }

        private sealed class ParameterCollection : ArrayList, IDataParameterCollection
        {
            public object? this[string parameterName] { get => null; set { } }
            public bool Contains(string parameterName) => false;
            public int IndexOf(string parameterName) => -1;
            public void RemoveAt(string parameterName) { }
        }

        private sealed class Parameter : IDbDataParameter
        {
            public DbType DbType { get; set; }
            public ParameterDirection Direction { get; set; }
            public bool IsNullable => false;
            public string ParameterName { get; set; } = "";
            public string SourceColumn { get; set; } = "";
            public DataRowVersion SourceVersion { get; set; }
            public object Value { get; set; } = null!;
            public byte Precision { get; set; }
            public byte Scale { get; set; }
            public int Size { get; set; }
        }
    }
}
