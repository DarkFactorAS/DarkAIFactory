using System.Data;
using AiAgent.Metrics;
using AiAgent.Runner;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

[Collection("LlmRateLimits")]
public sealed class LlmRateLimitTests
{
    private sealed class Database : IDbConnectionFactory
    {
        public List<(string Text, Dictionary<string, object> Values)> Commands { get; } = [];
        public IDbConnection CreateConnection() => throw new NotSupportedException();
        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText);
            Commands.Add((commandText, command.Values));
            return command;
        }
        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        private sealed class Command(string commandText) : IBluDbCommand
        {
            public Dictionary<string, object> Values { get; } = [];
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public IDataParameterCollection Parameters => throw new NotSupportedException();
            public int ExecuteNonQuery() => 1;
            public IDataReader ExecuteReader() => throw new NotSupportedException();
            public object ExecuteScalar() => throw new NotSupportedException();
            public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
            public void Prepare() => throw new NotSupportedException();
            public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
            public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();
            public IDbDataParameter AddParameter(string name, object value) { Values[name] = value; return null!; }
            public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction)
            {
                Values[name] = value;
                return null!;
            }
            public void AddClobParameter(string name, object value) => throw new NotSupportedException();
            public void Dispose() { }
        }
    }

    private sealed class Repository(bool fail = false) : ILlmRateLimitRepository
    {
        public List<(string Provider, IReadOnlyList<RunnerRateLimit> Limits)> Calls { get; } = [];
        public void Upsert(string provider, IReadOnlyList<RunnerRateLimit> limits)
        {
            if (fail) throw new InvalidOperationException("db down");
            Calls.Add((provider, limits));
        }
    }

    [Fact]
    public void RepositoryWritesOneRowPerLimit()
    {
        var database = new Database();
        var now = DateTime.UtcNow;
        new LlmRateLimitRepository(database).Upsert("claude",
            [new RunnerRateLimit("5h", 0.5, now.AddHours(1), now), new RunnerRateLimit("7d", 0.1, null, now)]);

        Assert.Equal(2, database.Commands.Count);
        Assert.Equal("5h", database.Commands[0].Values["@window"]);
        Assert.Equal("claude", database.Commands[0].Values["@provider"]);
        Assert.Equal(DBNull.Value, database.Commands[1].Values["@resets_at"]);
    }

    [Fact]
    public void ReportNormalisesTheProviderAndIgnoresEmptyInput()
    {
        var previous = LlmRateLimits.Repository;
        try
        {
            var repository = new Repository();
            LlmRateLimits.Repository = repository;
            var limit = new RunnerRateLimit("5h", 0.5, null, DateTime.UtcNow);
            LlmRateLimits.Report(" Claude ", [limit]);
            LlmRateLimits.Report("claude", null);
            LlmRateLimits.Report("claude", []);
            Assert.Equal("claude", Assert.Single(repository.Calls).Provider);

            LlmRateLimits.Repository = new Repository(fail: true);
            LlmRateLimits.Report("claude", [limit]); // logged, never thrown

            LlmRateLimits.Repository = null;
            LlmRateLimits.Report("claude", [limit]);
        }
        finally
        {
            LlmRateLimits.Repository = previous;
        }
    }
}
