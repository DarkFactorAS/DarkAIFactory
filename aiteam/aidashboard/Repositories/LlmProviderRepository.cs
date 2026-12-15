using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public sealed record LlmProviderItem(string Provider, bool Paused, bool Disabled, DateTime UpdatedAt);

public interface ILlmProviderRepository
{
    IReadOnlyList<LlmProviderItem> List();
    LlmProviderItem? Find(string provider);

    /// <summary>Sets paused and updated_at; null when the provider has no row.</summary>
    LlmProviderItem? SetPaused(string provider, bool paused);

    /// <summary>Sets disabled and updated_at; null when the provider has no row.</summary>
    LlmProviderItem? SetDisabled(string provider, bool disabled);
}

/// <summary>Maintains <c>llm_providers</c> (dbmigration <c>LlmProviders</c>).</summary>
public sealed class LlmProviderRepository(IDbConnectionFactory connectionFactory) : ILlmProviderRepository
{
    public IReadOnlyList<LlmProviderItem> List()
    {
        var result = new List<LlmProviderItem>();
        using var command = connectionFactory.CreateCommand(
            "SELECT `provider`, `paused`, `disabled`, `updated_at` FROM `llm_providers` ORDER BY `provider`");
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
            "SELECT `provider`, `paused`, `disabled`, `updated_at` FROM `llm_providers` WHERE `provider` = @provider");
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

    private static LlmProviderItem Read(System.Data.IDataReader reader) =>
        new(reader.GetString(0), Convert.ToInt64(reader.GetValue(1)) != 0,
            Convert.ToInt64(reader.GetValue(2)) != 0, reader.GetDateTime(3));
}
