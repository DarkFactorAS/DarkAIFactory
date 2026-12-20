using AiAgent.Core;
using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

/// <summary>Reads and writes agent_instances and system_shutdown. All timestamps come from the database clock.</summary>
public sealed class ShutdownRepository(IDbConnectionFactory connectionFactory) : IShutdownRepository
{
    public DateTime RegisterInstance(string instance)
    {
        using (var command = connectionFactory.CreateCommand(
            "INSERT INTO `agent_instances` (`instance`, `started_at`, `heartbeat_at`, `state`) " +
            "VALUES (@i, NOW(6), NOW(6), 'Running') " +
            "ON DUPLICATE KEY UPDATE `started_at` = VALUES(`started_at`), `heartbeat_at` = VALUES(`heartbeat_at`), `state` = 'Running'"))
        {
            command.AddParameter("@i", instance);
            command.ExecuteNonQuery();
        }

        using var select = connectionFactory.CreateCommand(
            "SELECT `started_at` FROM `agent_instances` WHERE `instance` = @i");
        select.AddParameter("@i", instance);
        var value = select.ExecuteScalar();
        return value is null or DBNull
            ? throw new InvalidOperationException($"Instance '{instance}' was not found after registering.")
            : Convert.ToDateTime(value);
    }

    public void MarkRestartedIfPending(DateTime startedAt)
    {
        using var command = connectionFactory.CreateCommand(MarkRestartedSql("@startedAt"));
        command.AddParameter("@startedAt", startedAt);
        command.ExecuteNonQuery();
    }

    public void Heartbeat(string instance, string state)
    {
        using (var command = connectionFactory.CreateCommand(
            "UPDATE `agent_instances` SET `heartbeat_at` = NOW(6), `state` = @state WHERE `instance` = @i"))
        {
            command.AddParameter("@state", state);
            command.AddParameter("@i", instance);
            command.ExecuteNonQuery();
        }

        // Re-evaluate the pending request on every heartbeat: an older pre-request instance may have stopped
        // (or gone stale) since this instance registered, and nothing else would mark the request restarted.
        using var mark = connectionFactory.CreateCommand(
            MarkRestartedSql("(SELECT `started_at` FROM `agent_instances` WHERE `instance` = @i)"));
        mark.AddParameter("@i", instance);
        mark.ExecuteNonQuery();
    }

    // MariaDB rejects a subquery on the table being updated, hence the derived table.
    // The request is only consumed once no instance that started before it is still active; otherwise an
    // instance started earlier would miss the shutdown. A late-starting instance ignores the old request anyway,
    // because pausing is tracked separately in system_pause.
    // Instances whose heartbeat is older than 90 seconds count as dead (same rule as the dashboard's
    // GetLiveInstances), so a crashed container that never wrote 'Stopped' cannot block the request forever.
    private static string MarkRestartedSql(string startedAtExpression) =>
        "UPDATE `system_shutdown` SET `state` = 'restarted', `restarted_at` = NOW(6) " +
        "WHERE `id` = (SELECT `id` FROM (SELECT MAX(`id`) AS `id` FROM `system_shutdown`) AS latest) " +
        "AND `state` = 'requested' AND `requested_at` < " + startedAtExpression + " " +
        "AND NOT EXISTS (SELECT 1 FROM `agent_instances` AS ai " +
        "WHERE ai.`state` IN ('Running', 'ShuttingDown') AND ai.`started_at` <= `system_shutdown`.`requested_at` " +
        "AND ai.`heartbeat_at` >= NOW(6) - INTERVAL 90 SECOND)";

    public bool IsPaused()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT " +
            "(SELECT COUNT(*) FROM `system_pause` " +
            "WHERE `id` = (SELECT MAX(`id`) FROM `system_pause`) AND `resumed_at` IS NULL) + " +
            "(SELECT COUNT(*) FROM `system_shutdown` " +
            "WHERE `id` = (SELECT MAX(`id`) FROM `system_shutdown`) AND `state` = 'requested')");
        // The dashboard's request path only writes system_shutdown, so a pending (not yet restarted) request
        // also counts as a pause; an explicit system_pause row is honoured as well.
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
