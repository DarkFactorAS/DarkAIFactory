using DFCommonLib.DataAccess;

namespace AiDashboard.Usage;

public sealed record StoredRateLimit(MeasuredWindow Measured, double? Budget, DateTime? CalibratedAt);

public interface ILlmUsageRepository
{
    /// <summary>Finished agent runs of the provider since <paramref name="since"/>, oldest first.</summary>
    IReadOnlyList<UsageEntry> ListRuns(string provider, DateTime since);

    /// <summary>The latest reported utilization per window of the provider.</summary>
    IReadOnlyList<StoredRateLimit> ListRateLimits(string provider);

    void SaveBudget(string provider, string window, double budget, DateTime calibratedAt);
}

/// <summary>Reads agent_runs (token usage) and llm_rate_limits (reported utilization, calibrated budget).</summary>
public sealed class LlmUsageRepository(IDbConnectionFactory connectionFactory) : ILlmUsageRepository
{
    public IReadOnlyList<UsageEntry> ListRuns(string provider, DateTime since)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `finished_at`, COALESCE(`input_tokens`, 0), COALESCE(`output_tokens`, 0), " +
            "COALESCE(`cache_write_tokens`, 0), COALESCE(`cache_read_tokens`, 0) FROM `agent_runs` " +
            "WHERE LOWER(`provider`) = @provider AND `finished_at` IS NOT NULL AND `finished_at` >= @since " +
            "ORDER BY `finished_at`");
        command.AddParameter("@provider", provider.ToLowerInvariant());
        command.AddParameter("@since", since, System.Data.DbType.DateTime, System.Data.ParameterDirection.Input);
        var result = new List<UsageEntry>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new UsageEntry(
                Utc(reader.GetDateTime(0)),
                Convert.ToInt64(reader.GetValue(1)),
                Convert.ToInt64(reader.GetValue(2)),
                Convert.ToInt64(reader.GetValue(3)),
                Convert.ToInt64(reader.GetValue(4))));
        }

        return result;
    }

    public IReadOnlyList<StoredRateLimit> ListRateLimits(string provider)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `window_name`, `utilization`, `resets_at`, `measured_at`, `budget`, `calibrated_at` " +
            "FROM `llm_rate_limits` WHERE `provider` = @provider");
        command.AddParameter("@provider", provider.ToLowerInvariant());
        var result = new List<StoredRateLimit>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new StoredRateLimit(
                new MeasuredWindow(
                    reader.GetString(0),
                    Convert.ToDouble(reader.GetValue(1)),
                    reader.IsDBNull(2) ? null : Utc(reader.GetDateTime(2)),
                    Utc(reader.GetDateTime(3))),
                reader.IsDBNull(4) ? null : Convert.ToDouble(reader.GetValue(4)),
                reader.IsDBNull(5) ? null : Utc(reader.GetDateTime(5))));
        }

        return result;
    }

    public void SaveBudget(string provider, string window, double budget, DateTime calibratedAt)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `llm_rate_limits` SET `budget` = @budget, `calibrated_at` = @calibrated_at " +
            "WHERE `provider` = @provider AND `window_name` = @window");
        command.AddParameter("@provider", provider.ToLowerInvariant());
        command.AddParameter("@window", window);
        command.AddParameter("@budget", budget);
        command.AddParameter("@calibrated_at", calibratedAt, System.Data.DbType.DateTime, System.Data.ParameterDirection.Input);
        command.ExecuteNonQuery();
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
