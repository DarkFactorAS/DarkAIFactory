using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

public sealed record LlmProviderState(string Provider, bool Paused, bool Disabled, DateTime UpdatedAt);

public interface ILlmProviderRepository
{
    Task<IReadOnlyList<LlmProviderState>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>The provider's paused state; false when the provider has no row.</summary>
    Task<bool> IsPausedAsync(string provider, CancellationToken cancellationToken = default);

    /// <summary>Sets paused and updated_at. False when the provider has no row.</summary>
    Task<bool> SetPausedAsync(string provider, bool paused, CancellationToken cancellationToken = default);
}

/// <summary>Maintains <c>llm_providers</c> (dbmigration <c>LlmProviders</c>).</summary>
public sealed class LlmProviderRepository(IDbConnectionFactory connectionFactory) : ILlmProviderRepository
{
    public Task<IReadOnlyList<LlmProviderState>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<LlmProviderState>>(() =>
        {
            var result = new List<LlmProviderState>();
            using var command = connectionFactory.CreateCommand(
                "SELECT `provider`, `paused`, `disabled`, `updated_at` FROM `llm_providers` ORDER BY `provider`");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new LlmProviderState(
                    reader.GetString(0), Convert.ToInt64(reader.GetValue(1)) != 0,
                    Convert.ToInt64(reader.GetValue(2)) != 0, reader.GetDateTime(3)));
            }

            return result;
        }, cancellationToken);

    public Task<bool> IsPausedAsync(string provider, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var command = connectionFactory.CreateCommand(
                "SELECT `paused` FROM `llm_providers` WHERE `provider` = @provider");
            command.AddParameter("@provider", provider);
            var value = command.ExecuteScalar();
            return value is not null and not DBNull && Convert.ToInt64(value) != 0;
        }, cancellationToken);

    public Task<bool> SetPausedAsync(string provider, bool paused, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var command = connectionFactory.CreateCommand(
                "UPDATE `llm_providers` SET `paused` = @paused, `updated_at` = CURRENT_TIMESTAMP " +
                "WHERE `provider` = @provider");
            command.AddParameter("@paused", paused ? 1 : 0);
            command.AddParameter("@provider", provider);
            if (command.ExecuteNonQuery() > 0)
            {
                return true;
            }

            // No changed rows can also mean the row already holds these values
            // (e.g. updated_at unchanged within the same second), so check existence.
            using var exists = connectionFactory.CreateCommand(
                "SELECT 1 FROM `llm_providers` WHERE `provider` = @provider");
            exists.AddParameter("@provider", provider);
            var value = exists.ExecuteScalar();
            return value is not null and not DBNull;
        }, cancellationToken);
}
