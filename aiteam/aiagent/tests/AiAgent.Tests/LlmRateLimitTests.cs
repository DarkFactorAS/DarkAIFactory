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
        /// <summary>Stateful table keyed by (provider, window) that emulates the upsert's ON DUPLICATE KEY UPDATE.</summary>
        public Dictionary<(string Provider, string Window), (double Utilization, object ResetsAt, DateTime MeasuredAt)> Rows { get; } = [];
        public IDbConnection CreateConnection() => throw new NotSupportedException();
        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText, this);
            Commands.Add((commandText, command.Values));
            return command;
        }
        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        // Models the guarded upsert: the SQL must carry the measured_at guards, and they are applied to the stored row.
        private void Apply(string text, Dictionary<string, object> values)
        {
            Assert.Contains("ON DUPLICATE KEY UPDATE", text);
            Assert.Contains("`utilization` = IF(VALUES(`measured_at`) >= `measured_at`, VALUES(`utilization`), `utilization`)", text);
            Assert.Contains("`resets_at` = IF(VALUES(`measured_at`) >= `measured_at`, VALUES(`resets_at`), `resets_at`)", text);
            Assert.Contains("`measured_at` = GREATEST(`measured_at`, VALUES(`measured_at`))", text);

            var key = ((string)values["@provider"], (string)values["@window"]);
            var incoming = ((double)values["@utilization"], values["@resets_at"], (DateTime)values["@measured_at"]);
            if (Rows.TryGetValue(key, out var existing))
            {
                var newer = incoming.Item3 >= existing.MeasuredAt;
                incoming = (newer ? incoming.Item1 : existing.Utilization,
                    newer ? incoming.Item2 : existing.ResetsAt,
                    incoming.Item3 > existing.MeasuredAt ? incoming.Item3 : existing.MeasuredAt);
            }
            Rows[key] = incoming;
        }

        private sealed class Command(string commandText, Database database) : IBluDbCommand
        {
            public Dictionary<string, object> Values { get; } = [];
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public IDataParameterCollection Parameters => throw new NotSupportedException();
            public int ExecuteNonQuery()
            {
                database.Apply(CommandText, Values);
                return 1;
            }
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
    public void RepositoryKeepsTheNewestMeasurementPerWindow()
    {
        var database = new Database();
        var repository = new LlmRateLimitRepository(database);
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var key = ("claude", "5h");

        repository.Upsert("claude", [new RunnerRateLimit("5h", 0.5, t0.AddHours(1), t0)]);

        // A newer measurement replaces the stored row.
        repository.Upsert("claude", [new RunnerRateLimit("5h", 0.7, t0.AddHours(2), t0.AddMinutes(5))]);
        Assert.Equal((0.7, (object)t0.AddHours(2), t0.AddMinutes(5)), database.Rows[key]);

        // An older measurement must not overwrite it.
        repository.Upsert("claude", [new RunnerRateLimit("5h", 0.1, null, t0.AddMinutes(-5))]);
        Assert.Equal((0.7, (object)t0.AddHours(2), t0.AddMinutes(5)), database.Rows[key]);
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
