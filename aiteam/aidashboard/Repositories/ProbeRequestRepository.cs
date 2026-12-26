using System.Data;
using DFCommonLib.DataAccess;

namespace AiDashboard.Usage;

/// <summary>A row of <c>llm_probe_requests</c>; times are UTC.</summary>
public sealed record ProbeRequestView(long Id, string Status, string? Error, DateTime RequestedAt, DateTime? CompletedAt);

public interface IProbeRequestRepository
{
    /// <summary>
    /// Queues a Claude probe unless one is pending/running or finished (done) less than 30 seconds ago; in
    /// that case the existing row is returned.
    /// </summary>
    ProbeRequestView RequestClaude(string? requestedBy);

    /// <summary>The request with this id, or null.</summary>
    ProbeRequestView? Get(long id);
}

/// <summary>
/// Reads and writes <c>llm_probe_requests</c> (dbmigration DFAI-732). The dashboard only queues the request;
/// the agent claims and runs it. Timestamps come from the database clock in UTC.
/// </summary>
public sealed class ProbeRequestRepository(IDbConnectionFactory connectionFactory) : IProbeRequestRepository
{
    private const string Claude = "claude";
    private const string LockName = "aidashboard.llm_probe_requests.request";
    private const string Columns = "`id`, `status`, `error`, `requested_at`, `completed_at`";

    public ProbeRequestView RequestClaude(string? requestedBy)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open) connection.Open();

        // A named lock serializes check + insert, as FOR UPDATE locks nothing when no row matches.
        using (var acquire = Command(connection, null, "SELECT GET_LOCK(@name, 30)", ("@name", LockName)))
        {
            var got = acquire.ExecuteScalar();
            if (got is null || got is DBNull || Convert.ToInt64(got) != 1)
            {
                throw new InvalidOperationException("Could not obtain the probe request lock.");
            }
        }

        try
        {
            return RequestLocked(connection, requestedBy);
        }
        finally
        {
            using var release = Command(connection, null, "SELECT RELEASE_LOCK(@name)", ("@name", LockName));
            release.ExecuteScalar();
        }
    }

    private static ProbeRequestView RequestLocked(IDbConnection connection, string? requestedBy)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            var existing = Query(connection, transaction,
                $"SELECT {Columns} FROM `llm_probe_requests` WHERE `provider` = @p AND `status` IN ('pending','running') " +
                "ORDER BY `id` DESC LIMIT 1 FOR UPDATE", ("@p", Claude))
                ?? Query(connection, transaction,
                $"SELECT {Columns} FROM `llm_probe_requests` WHERE `provider` = @p AND `status` = 'done' " +
                "AND `completed_at` > UTC_TIMESTAMP(6) - INTERVAL 30 SECOND ORDER BY `id` DESC LIMIT 1 FOR UPDATE",
                ("@p", Claude));
            if (existing is not null)
            {
                transaction.Commit();
                return existing;
            }

            using (var insert = Command(connection, transaction,
                "INSERT INTO `llm_probe_requests` (`provider`, `requested_at`, `requested_by`, `status`) " +
                "VALUES (@p, UTC_TIMESTAMP(6), @by, 'pending')",
                ("@p", Claude), ("@by", (object?)requestedBy ?? DBNull.Value)))
            {
                insert.ExecuteNonQuery();
            }

            object? id;
            using (var idCmd = Command(connection, transaction, "SELECT LAST_INSERT_ID()"))
            {
                id = idCmd.ExecuteScalar();
            }

            if (id is null || id is DBNull) throw new InvalidOperationException("The inserted probe request has no id.");
            var created = Query(connection, transaction,
                $"SELECT {Columns} FROM `llm_probe_requests` WHERE `id` = @id", ("@id", id))
                ?? throw new InvalidOperationException("The inserted probe request has no row.");
            transaction.Commit();
            return created;
        }
        catch
        {
            try { transaction.Rollback(); } catch { /* already finished */ }
            throw;
        }
    }

    public ProbeRequestView? Get(long id)
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM `llm_probe_requests` WHERE `id` = @id");
        command.AddParameter("@id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static ProbeRequestView? Query(IDbConnection connection, IDbTransaction transaction, string sql,
        params (string Name, object Value)[] values)
    {
        using var command = Command(connection, transaction, sql, values);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static ProbeRequestView Read(IDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4));

    private static IDbCommand Command(IDbConnection connection, IDbTransaction? transaction, string sql,
        params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }
}
