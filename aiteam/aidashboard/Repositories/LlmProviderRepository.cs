using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public sealed record LlmProviderItem(
    string Provider,
    bool Paused,
    bool Disabled,
    DateTime UpdatedAt,
    bool AutoPaused = false,
    string? AutoPauseReason = null,
    DateTime? AutoPausedAt = null,
    DateTime? AutoPauseResetsAt = null,
    DateTime? AutoPauseSuppressedUntil = null);

public interface ILlmProviderRepository
{
    IReadOnlyList<LlmProviderItem> List();
    LlmProviderItem? Find(string provider);

    /// <summary>Sets paused and updated_at; null when the provider has no row.</summary>
    LlmProviderItem? SetPaused(string provider, bool paused);

    /// <summary>Sets disabled and updated_at; null when the provider has no row.</summary>
    LlmProviderItem? SetDisabled(string provider, bool disabled);

    /// <summary>
    /// Marks the provider auto-paused (reason, now, resets_at; clears suppressed_until). Never touches
    /// <c>paused</c>. Null when the provider has no row.
    /// </summary>
    LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt);

    /// <summary>
    /// Clears auto_paused and sets suppressed_until; reason/resets_at stay as history. Never touches
    /// <c>paused</c>. Null when the provider has no row.
    /// </summary>
    LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil);
}

/// <summary>Maintains <c>llm_providers</c> (dbmigration <c>LlmProviders</c>).</summary>
public sealed class LlmProviderRepository(IDbConnectionFactory connectionFactory) : ILlmProviderRepository
{
    public IReadOnlyList<LlmProviderItem> List()
    {
        var result = new List<LlmProviderItem>();
        using var command = connectionFactory.CreateCommand(
            "SELECT `provider`, `paused`, `disabled`, `updated_at`, `auto_paused`, `auto_pause_reason`, `auto_paused_at`, `auto_pause_resets_at`, `auto_pause_suppressed_until` FROM `llm_providers` ORDER BY `provider`");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(Read(reader));
        }

        return result;
    }

    public LlmProviderItem? Find(string provider)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `provider`, `paused`, `disabled`, `updated_at`, `auto_paused`, `auto_pause_reason`, `auto_paused_at`, `auto_pause_resets_at`, `auto_pause_suppressed_until` FROM `llm_providers` WHERE `provider` = @provider");
        command.AddParameter("@provider", provider);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public LlmProviderItem? SetPaused(string provider, bool paused)
    {
        using (var command = connectionFactory.CreateCommand(
            "UPDATE `llm_providers` SET `paused` = @paused, `updated_at` = CURRENT_TIMESTAMP " +
            "WHERE `provider` = @provider"))
        {
            command.AddParameter("@paused", paused ? 1 : 0);
            command.AddParameter("@provider", provider);
            command.ExecuteNonQuery();
        }

        return Find(provider);
    }

    public LlmProviderItem? SetDisabled(string provider, bool disabled)
    {
        using (var command = connectionFactory.CreateCommand(
            "UPDATE `llm_providers` SET `disabled` = @disabled, `updated_at` = CURRENT_TIMESTAMP " +
            "WHERE `provider` = @provider"))
        {
            command.AddParameter("@disabled", disabled ? 1 : 0);
            command.AddParameter("@provider", provider);
            command.ExecuteNonQuery();
        }

        return Find(provider);
    }

    public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt)
    {
        using (var command = connectionFactory.CreateCommand(
            "UPDATE `llm_providers` SET `auto_paused` = 1, `auto_pause_reason` = @reason, " +
            "`auto_paused_at` = @now, `auto_pause_resets_at` = @resetsAt, `auto_pause_suppressed_until` = NULL, " +
            "`updated_at` = CURRENT_TIMESTAMP WHERE `provider` = @provider " +
            "AND `disabled` = 0 AND `paused` = 0 AND `auto_paused` = 0 " +
            "AND (`auto_pause_suppressed_until` IS NULL OR `auto_pause_suppressed_until` <= @now)"))
        {
            command.AddParameter("@reason", reason);
            command.AddParameter("@now", DateTime.UtcNow);
            command.AddParameter("@resetsAt", resetsAt.HasValue ? resetsAt.Value : DBNull.Value);
            command.AddParameter("@provider", provider);
            // Conditional write: if the row is no longer eligible (e.g. a resume landed), nothing is changed.
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }
        }

        return Find(provider);
    }

    public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil)
    {
        using (var command = connectionFactory.CreateCommand(
            "UPDATE `llm_providers` SET `auto_paused` = 0, `auto_pause_suppressed_until` = @until, " +
            "`updated_at` = CURRENT_TIMESTAMP WHERE `provider` = @provider"))
        {
            command.AddParameter("@until", suppressedUntil);
            command.AddParameter("@provider", provider);
            command.ExecuteNonQuery();
        }

        return Find(provider);
    }

    private static DateTime? ReadDate(System.Data.IDataReader reader, int i) =>
        reader.IsDBNull(i) ? null : reader.GetDateTime(i);

    private static LlmProviderItem Read(System.Data.IDataReader reader) =>
        new(reader.GetString(0), Convert.ToInt64(reader.GetValue(1)) != 0,
            Convert.ToInt64(reader.GetValue(2)) != 0, reader.GetDateTime(3),
            !reader.IsDBNull(4) && Convert.ToInt64(reader.GetValue(4)) != 0,
            reader.IsDBNull(5) ? null : reader.GetString(5),
            ReadDate(reader, 6), ReadDate(reader, 7), ReadDate(reader, 8));
}
