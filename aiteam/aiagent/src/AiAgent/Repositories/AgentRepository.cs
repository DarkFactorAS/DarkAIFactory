using AiAgent.Core;
using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

/// <summary>Reads agent_definitions, agent_capabilities and agent_projects.</summary>
public sealed class AgentRepository(IDbConnectionFactory connectionFactory) : IAgentRepository
{
    // A NULL or empty llm_model means "Default": use the provider's default row in llm_models. An empty default
    // model stays empty, so the CLI picks its own default (no --model flag).
    private const string ResolvedModel =
        "COALESCE(NULLIF(TRIM(`llm_model`), ''), (SELECT m.`model` FROM `llm_models` m " +
        "WHERE m.`llm_provider` = `agent_definitions`.`llm_provider` AND m.`is_default` = TRUE " +
        "ORDER BY m.`sort_order`, m.`id` LIMIT 1))";

    // DFAI-477: status of the resolved model's llm_models row (active/inactive). A model without a row
    // (custom name) counts as active.
    private const string Columns =
        "`id`, `name`, `role`, `behavior`, `llm_provider`, " + ResolvedModel + " AS `llm_model`, " +
        "`enabled`, `deleted_at`, `poll_interval_seconds`, " +
        "COALESCE((SELECT s.`status` FROM `llm_models` s " +
        "WHERE s.`llm_provider` = `agent_definitions`.`llm_provider` AND s.`model` = " + ResolvedModel + " " +
        "ORDER BY s.`sort_order`, s.`id` LIMIT 1), 'active') AS `llm_model_status`, " +
        // A provider without a llm_providers row counts as not paused.
        "COALESCE((SELECT p.`paused` FROM `llm_providers` p " +
        "WHERE p.`provider` = `agent_definitions`.`llm_provider` LIMIT 1), FALSE) AS `provider_paused`, " +
        "COALESCE((SELECT p.`disabled` FROM `llm_providers` p " +
        "WHERE p.`provider` = `agent_definitions`.`llm_provider` LIMIT 1), FALSE) AS `provider_disabled`, " +
        "COALESCE((SELECT p.`auto_paused` FROM `llm_providers` p " +
        "WHERE p.`provider` = `agent_definitions`.`llm_provider` LIMIT 1), FALSE) AS `provider_auto_paused`, " +
        "(SELECT p.`auto_pause_reason` FROM `llm_providers` p " +
        "WHERE p.`provider` = `agent_definitions`.`llm_provider` LIMIT 1) AS `provider_auto_pause_reason`";

    public IReadOnlyList<AgentDefinition> GetEnabledAgents()
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM `agent_definitions` WHERE `enabled` = TRUE AND `deleted_at` IS NULL ORDER BY `id`");
        using var reader = command.ExecuteReader();
        var agents = new List<AgentDefinition>();
        while (reader.Read())
        {
            agents.Add(Map(reader));
        }

        return agents;
    }

    public IReadOnlyList<AgentDefinition> GetAllAgents()
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM `agent_definitions` ORDER BY `id`");
        using var reader = command.ExecuteReader();
        var agents = new List<AgentDefinition>();
        while (reader.Read())
        {
            agents.Add(Map(reader));
        }

        return agents;
    }

    public AgentDefinition? GetAgent(long agentId)
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM `agent_definitions` WHERE `id` = @id");
        command.AddParameter("@id", agentId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    public IReadOnlySet<AgentCapabilityKind> GetEnabledCapabilities(long agentId)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `capability` FROM `agent_capabilities` WHERE `agent_id` = @id AND `enabled` = TRUE");
        command.AddParameter("@id", agentId);
        using var reader = command.ExecuteReader();
        var result = new HashSet<AgentCapabilityKind>();
        while (reader.Read())
        {
            if (Enum.TryParse<AgentCapabilityKind>(reader.GetString(0), ignoreCase: true, out var kind))
            {
                result.Add(kind);
            }
        }

        return result;
    }

    /// <summary>
    /// Project keys the agent works on. When <c>agent_definitions.all_projects</c> is TRUE this is every
    /// <c>manager_projects.project_key</c> (so projects added later are picked up on the next poll); otherwise only
    /// the agent's <c>agent_projects</c> rows. UNION removes duplicates.
    /// </summary>
    public IReadOnlyList<string> GetProjectKeys(long agentId)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `project_key` FROM `manager_projects` WHERE EXISTS " +
            "(SELECT 1 FROM `agent_definitions` WHERE `id` = @id AND `all_projects` = TRUE) " +
            "UNION SELECT `project_key` FROM `agent_projects` WHERE `agent_id` = @id ORDER BY `project_key`");
        command.AddParameter("@id", agentId);
        using var reader = command.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private static AgentDefinition Map(System.Data.IDataReader reader) => new(
        reader.GetInt64(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("name")),
        reader.GetString(reader.GetOrdinal("role")),
        reader.GetString(reader.GetOrdinal("behavior")),
        reader.GetString(reader.GetOrdinal("llm_provider")),
        reader.IsDBNull(reader.GetOrdinal("llm_model")) ? null : reader.GetString(reader.GetOrdinal("llm_model")),
        reader.GetBoolean(reader.GetOrdinal("enabled")),
        !reader.IsDBNull(reader.GetOrdinal("deleted_at")),
        reader.IsDBNull(reader.GetOrdinal("poll_interval_seconds"))
            ? AgentDefinition.DefaultPollIntervalSeconds
            : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("poll_interval_seconds"))),
        reader.IsDBNull(reader.GetOrdinal("llm_model_status"))
            ? AgentDefinition.StatusActive
            : Convert.ToString(reader.GetValue(reader.GetOrdinal("llm_model_status"))),
        !reader.IsDBNull(reader.GetOrdinal("provider_paused"))
        && Convert.ToInt64(reader.GetValue(reader.GetOrdinal("provider_paused"))) != 0,
        !reader.IsDBNull(reader.GetOrdinal("provider_disabled"))
        && Convert.ToInt64(reader.GetValue(reader.GetOrdinal("provider_disabled"))) != 0,
        !reader.IsDBNull(reader.GetOrdinal("provider_auto_paused"))
        && Convert.ToInt64(reader.GetValue(reader.GetOrdinal("provider_auto_paused"))) != 0,
        reader.IsDBNull(reader.GetOrdinal("provider_auto_pause_reason"))
            ? null
            : Convert.ToString(reader.GetValue(reader.GetOrdinal("provider_auto_pause_reason"))));
}
