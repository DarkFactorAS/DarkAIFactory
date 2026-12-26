using DFCommonLib.DataAccess;

namespace AiAgent.Metrics;

/// <summary>llm_probe_requests: "measure now" requests from the dashboard, answered by the orchestrators.</summary>
public interface IProbeRequestRepository
{
    /// <summary>Atomically claims the oldest pending Claude request for <paramref name="instance"/>; null when none.</summary>
    long? ClaimNext(string instance);

    /// <summary>Finishes a request this instance claimed (only a running row changes).</summary>
    void Complete(long id, string status, string? error);

    /// <summary>Fails pending or running requests older than 5 minutes; returns the number of rows changed.</summary>
    int ExpireStale();
}

public sealed class ProbeRequestRepository(IDbConnectionFactory connectionFactory) : IProbeRequestRepository
{
    public long? ClaimNext(string instance)
    {
        using (var update = connectionFactory.CreateCommand(
            "UPDATE `llm_probe_requests` SET `status` = 'running', `claimed_by` = @instance, `claimed_at` = UTC_TIMESTAMP(6) " +
            "WHERE `status` = 'pending' AND `provider` = 'claude' ORDER BY `requested_at`, `id` LIMIT 1"))
        {
            update.AddParameter("@instance", instance);
            if (update.ExecuteNonQuery() != 1)
            {
                return null;
            }
        }

        using var select = connectionFactory.CreateCommand(
            "SELECT `id` FROM `llm_probe_requests` WHERE `status` = 'running' AND `claimed_by` = @instance " +
            "ORDER BY `claimed_at` DESC, `id` DESC LIMIT 1");
        select.AddParameter("@instance", instance);
        var value = select.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    public void Complete(long id, string status, string? error)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `llm_probe_requests` SET `status` = @status, `error` = @error, `completed_at` = UTC_TIMESTAMP(6) " +
            "WHERE `id` = @id AND `status` = 'running'");
        command.AddParameter("@status", status);
        command.AddParameter("@error", error is { Length: > 300 } ? error[..300] : (object?)error ?? DBNull.Value);
        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
    }

    public int ExpireStale()
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `llm_probe_requests` SET `status` = 'failed', `error` = 'No answer within 5 minutes.', " +
            "`completed_at` = UTC_TIMESTAMP(6) WHERE `status` IN ('pending', 'running') " +
            "AND `requested_at` < UTC_TIMESTAMP(6) - INTERVAL 5 MINUTE");
        return command.ExecuteNonQuery();
    }
}
