using System.Data;
using DFCommonLib.DataAccess;

namespace AiDashboard.Shutdown;

public sealed record SystemShutdownView(long Id, DateTime RequestedAt, string? RequestedBy, string State, DateTime? RestartedAt);

public sealed record AgentInstanceView(string Instance, DateTime StartedAt, DateTime HeartbeatAt, string State);

public interface ISystemShutdownRepository
{
    /// <summary>The newest shutdown request (highest id), or null when there is none.</summary>
    SystemShutdownView? GetLatest();

    /// <summary>
    /// Agent instances that are not stopped and whose heartbeat is within the liveness window
    /// (three host scans, at least 90 seconds).
    /// </summary>
    IReadOnlyList<AgentInstanceView> GetLiveInstances();

    /// <summary>Records a shutdown request. Null when one is already in state 'requested'.</summary>
    SystemShutdownView? Request(string? requestedBy);
}

/// <summary>
/// Reads and writes <c>system_shutdown</c> and <c>agent_instances</c> (dbmigration DFAI-611). Timestamps always come
/// from the database clock. The dashboard only records the request; it never touches Docker.
/// </summary>
public sealed class SystemShutdownRepository(IDbConnectionFactory connectionFactory, IConfiguration configuration)
    : ISystemShutdownRepository
{
    private const int MinLivenessSeconds = 90;
    private const int MissedScansBeforeStale = 3;
    private const int DefaultScanSeconds = 30;
    private const int MinScanSeconds = 5;
    private const string RequestLockName = "aidashboard.system_shutdown.request";
    private const string Columns = "`id`, `requested_at`, `requested_by`, `state`, `restarted_at`";

    public SystemShutdownView? GetLatest()
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM `system_shutdown` ORDER BY `id` DESC LIMIT 1");
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public IReadOnlyList<AgentInstanceView> GetLiveInstances()
    {
        var result = new List<AgentInstanceView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT `instance`, `started_at`, `heartbeat_at`, `state` FROM `agent_instances` " +
            "WHERE `heartbeat_at` >= NOW(6) - INTERVAL @seconds SECOND AND `state` <> 'Stopped' ORDER BY `instance`");
        command.AddParameter("@seconds", LivenessSeconds(configuration["PollIntervalSeconds"]));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new AgentInstanceView(
                reader.GetString(0), reader.GetDateTime(1), reader.GetDateTime(2), reader.GetString(3)));
        }

        return result;
    }

    /// <summary>
    /// AgentHost writes one heartbeat per host scan, every shared-config <c>PollIntervalSeconds</c> (minimum 5).
    /// An instance only counts as dead after missing several scans, so a long scan interval does not hide
    /// healthy containers.
    /// </summary>
    internal static long LivenessSeconds(string? pollIntervalSeconds)
    {
        var scan = int.TryParse(pollIntervalSeconds, out var parsed) ? Math.Max(MinScanSeconds, parsed) : DefaultScanSeconds;
        return Math.Max(MinLivenessSeconds, (long)scan * MissedScansBeforeStale);
    }

    public SystemShutdownView? Request(string? requestedBy)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open) connection.Open();

        // FOR UPDATE locks nothing when no 'requested' row exists, so concurrent requests could both pass the check.
        // A named lock serializes check + insert; the second caller then sees the pending row and gets null (409).
        using (var acquire = Command(connection, null, "SELECT GET_LOCK(@name, 30)", ("@name", RequestLockName)))
        {
            var got = acquire.ExecuteScalar();
            if (got is null || got is DBNull || Convert.ToInt64(got) != 1)
            {
                throw new InvalidOperationException("Could not obtain the system_shutdown request lock.");
            }
        }

        try
        {
            return RequestLocked(connection, requestedBy);
        }
        finally
        {
            using var release = Command(connection, null, "SELECT RELEASE_LOCK(@name)", ("@name", RequestLockName));
            release.ExecuteScalar();
        }
    }

    private SystemShutdownView? RequestLocked(IDbConnection connection, string? requestedBy)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            using (var check = Command(connection, transaction,
                "SELECT `id` FROM `system_shutdown` WHERE `state` = 'requested' FOR UPDATE"))
            {
                if (check.ExecuteScalar() is not null)
                {
                    transaction.Rollback();
                    return null;
                }
            }

            using (var insert = Command(connection, transaction,
                "INSERT INTO `system_shutdown` (`requested_by`) VALUES (@by)", ("@by", (object?)requestedBy ?? DBNull.Value)))
            {
                insert.ExecuteNonQuery();
            }

            SystemShutdownView? created;
            using (var select = Command(connection, transaction,
                $"SELECT {Columns} FROM `system_shutdown` WHERE `id` = LAST_INSERT_ID()"))
            using (var reader = select.ExecuteReader())
            {
                created = reader.Read() ? Read(reader) : null;
            }

            if (created is null) throw new InvalidOperationException("The inserted shutdown has no row.");
            transaction.Commit();
            return created;
        }
        catch
        {
            try { transaction.Rollback(); } catch { /* already finished */ }
            throw;
        }
    }

    private static SystemShutdownView Read(IDataReader reader) => new(
        reader.GetInt64(0), reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4));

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
