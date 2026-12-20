using System.Data;
using DFCommonLib.DataAccess;

namespace AiDashboard.Shutdown;

public sealed record SystemShutdownView(long Id, DateTime RequestedAt, string? RequestedBy, string State, DateTime? RestartedAt);

public sealed record SystemPauseView(long Id, DateTime PausedAt, string? PausedBy, DateTime? ResumedAt, string? ResumedBy);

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

    /// <summary>The newest pause (highest id), or null when there is none.</summary>
    SystemPauseView? GetLatestPause();

    /// <summary>
    /// Records a shutdown request and starts a pause atomically. Null when a request is 'requested' or a pause is active.
    /// </summary>
    SystemShutdownView? Request(string? requestedBy);

    /// <summary>Ends the active pause and closes the pending request. Null when no pause is active.</summary>
    SystemPauseView? Resume(string? resumedBy);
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

    private const string PauseColumns = "`id`, `paused_at`, `paused_by`, `resumed_at`, `resumed_by`";

    public SystemPauseView? GetLatestPause()
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {PauseColumns} FROM `system_pause` ORDER BY `id` DESC LIMIT 1");
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadPause(reader) : null;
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

    public SystemShutdownView? Request(string? requestedBy) =>
        WithLock(connection => RequestLocked(connection, requestedBy));

    public SystemPauseView? Resume(string? resumedBy) =>
        WithLock(connection => ResumeLocked(connection, resumedBy));

    private T WithLock<T>(Func<IDbConnection, T> action)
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
            return action(connection);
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

            using (var active = Command(connection, transaction, ActivePauseSql))
            {
                if (active.ExecuteScalar() is not null)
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

            // Capture the shutdown id before the pause insert changes LAST_INSERT_ID().
            object? shutdownId;
            using (var idCmd = Command(connection, transaction, "SELECT LAST_INSERT_ID()"))
            {
                shutdownId = idCmd.ExecuteScalar();
            }

            if (shutdownId is null || shutdownId is DBNull) throw new InvalidOperationException("The inserted shutdown has no id.");

            using (var pause = Command(connection, transaction,
                "INSERT INTO `system_pause` (`paused_by`) VALUES (@by)", ("@by", (object?)requestedBy ?? DBNull.Value)))
            {
                pause.ExecuteNonQuery();
            }

            SystemShutdownView? created;
            using (var select = Command(connection, transaction,
                $"SELECT {Columns} FROM `system_shutdown` WHERE `id` = @id", ("@id", shutdownId)))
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

    // The active pause is the newest row, and only when it has not been resumed.
    private const string ActivePauseSql =
        "SELECT `id` FROM `system_pause` WHERE `id` = (SELECT MAX(`id`) FROM `system_pause`) AND `resumed_at` IS NULL FOR UPDATE";

    private SystemPauseView? ResumeLocked(IDbConnection connection, string? resumedBy)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            object? id;
            using (var active = Command(connection, transaction, ActivePauseSql))
            {
                id = active.ExecuteScalar();
            }

            if (id is null || id is DBNull)
            {
                transaction.Rollback();
                return null;
            }

            using (var update = Command(connection, transaction,
                "UPDATE `system_pause` SET `resumed_at` = NOW(6), `resumed_by` = @by WHERE `id` = @id",
                ("@by", (object?)resumedBy ?? DBNull.Value), ("@id", id)))
            {
                update.ExecuteNonQuery();
            }

            using (var close = Command(connection, transaction,
                "UPDATE `system_shutdown` SET `state` = 'restarted', `restarted_at` = NOW(6) WHERE `state` = 'requested'"))
            {
                close.ExecuteNonQuery();
            }

            SystemPauseView? resumed;
            using (var select = Command(connection, transaction,
                $"SELECT {PauseColumns} FROM `system_pause` WHERE `id` = @id", ("@id", id)))
            using (var reader = select.ExecuteReader())
            {
                resumed = reader.Read() ? ReadPause(reader) : null;
            }

            if (resumed is null) throw new InvalidOperationException("The resumed pause has no row.");
            transaction.Commit();
            return resumed;
        }
        catch
        {
            try { transaction.Rollback(); } catch { /* already finished */ }
            throw;
        }
    }

    private static SystemPauseView ReadPause(IDataReader reader) => new(
        reader.GetInt64(0), reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetString(4));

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
