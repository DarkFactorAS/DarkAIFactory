using AiAgent.Core;
using AiAgent.Runner;
using DFCommonLib.DataAccess;
using DFCommonLib.Logger;

namespace AiAgent.Metrics;

public interface ILlmRateLimitRepository
{
    /// <summary>Stores the latest measurement per provider and window; an older measurement never overwrites a newer one.</summary>
    void Upsert(string provider, IReadOnlyList<RunnerRateLimit> limits);
}

/// <summary>llm_rate_limits: the quota utilization the providers last reported, read by the dashboard's usage panel.</summary>
public sealed class LlmRateLimitRepository(IDbConnectionFactory connectionFactory) : ILlmRateLimitRepository
{
    public void Upsert(string provider, IReadOnlyList<RunnerRateLimit> limits)
    {
        foreach (var limit in limits)
        {
            // MariaDB evaluates the assignments left to right, so measured_at is compared before it is replaced.
            using var command = connectionFactory.CreateCommand(
                "INSERT INTO `llm_rate_limits` (`provider`, `window_name`, `utilization`, `resets_at`, `measured_at`) " +
                "VALUES (@provider, @window, @utilization, @resets_at, @measured_at) ON DUPLICATE KEY UPDATE " +
                "`utilization` = IF(VALUES(`measured_at`) >= `measured_at`, VALUES(`utilization`), `utilization`), " +
                "`resets_at` = IF(VALUES(`measured_at`) >= `measured_at`, VALUES(`resets_at`), `resets_at`), " +
                "`measured_at` = GREATEST(`measured_at`, VALUES(`measured_at`))");
            command.AddParameter("@provider", provider);
            command.AddParameter("@window", limit.Window);
            command.AddParameter("@utilization", limit.Utilization);
            command.AddParameter("@resets_at", (object?)limit.ResetsAt ?? DBNull.Value, System.Data.DbType.DateTime, System.Data.ParameterDirection.Input);
            command.AddParameter("@measured_at", limit.MeasuredAt, System.Data.DbType.DateTime, System.Data.ParameterDirection.Input);
            command.ExecuteNonQuery();
        }
    }
}

/// <summary>
/// Process-wide sink for the rate limits the runner reports (set once at startup, like
/// <see cref="AgentRunRecorder.AddUsageToCurrent"/>). A failure is logged and never breaks the call.
/// </summary>
public static class LlmRateLimits
{
    public static ILlmRateLimitRepository? Repository { get; set; }

    public static void Report(string provider, IReadOnlyList<RunnerRateLimit>? limits)
    {
        if (Repository is not { } repository || limits is not { Count: > 0 })
        {
            return;
        }

        try
        {
            repository.Upsert(provider.Trim().ToLowerInvariant(), limits);
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, "RateLimits", $"Could not store rate limits: {exception.Message}");
        }
    }
}
