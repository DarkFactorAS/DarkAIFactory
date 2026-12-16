using System.Data;
using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public sealed record AgentCapabilityView(string Capability, bool Enabled);

/// <summary>Last failure recorded for an agent (DFAI-268). The message is already cleaned by aiagent.</summary>
public sealed record AgentLastErrorView(DateTime At, string? Capability, string? IssueKey, string? Message)
{
    /// <summary>How long an error stays visible.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>
    /// Null when there is no error or it is older than <see cref="MaxAge"/>. The stored time is UTC. The message is
    /// trimmed defensively to its first line and 300 characters, in case a row was written by something else.
    /// </summary>
    public static AgentLastErrorView? From(
        DateTime? atUtc, string? capability, string? issueKey, string? message, DateTime nowUtc)
    {
        if (atUtc is null)
        {
            return null;
        }

        var at = DateTime.SpecifyKind(atUtc.Value, DateTimeKind.Utc);
        if (nowUtc - at > MaxAge)
        {
            return null;
        }

        var line = message?.Split('\n', 2)[0].Trim();
        if (line is { Length: > 300 })
        {
            line = line[..300];
        }

        return new AgentLastErrorView(at, capability, issueKey, string.IsNullOrEmpty(line) ? null : line);
    }
}

public sealed record AgentStatusView(
    string State, string? CurrentIssueKey, string? CurrentCapability, DateTime? HeartbeatAt,
    AgentLastErrorView? LastError = null);

public sealed record AgentView(
    long Id, string Name, string Role, string Behavior, string LlmProvider, string? LlmModel, bool Enabled,
    DateTime CreatedAt, DateTime UpdatedAt, IReadOnlyList<AgentCapabilityView> Capabilities,
    IReadOnlyList<string> Projects, AgentStatusView? Status, string? Container = null,
    int PollIntervalSeconds = 30, int? SortOrder = null, bool AllProjects = false);

public sealed record AgentWrite(
    string Name, string Role, string Behavior, string LlmProvider, string? LlmModel, bool Enabled,
    IReadOnlyList<AgentCapabilityView> Capabilities, IReadOnlyList<string> Projects, string? Container = null,
    int? PollIntervalSeconds = null, bool AllProjects = false);

/// <summary>
/// One entry of the model dropdown, from <c>llm_models</c>. <see cref="Model"/> is the value passed to the CLI;
/// an empty value means the CLI picks its own default.
/// </summary>
public sealed record LlmModelView(string LlmProvider, string Name, string Model, bool IsDefault, string Status = "active");

public interface IAgentDefinitionRepository
{
    /// <summary>Active models only, plus the model agent <paramref name="includeAgentId"/> currently uses (any status).</summary>
    IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null);
    IReadOnlyList<AgentView> List();
    AgentView? Find(long id);
    bool NameExists(string name, long? excludeId);
    IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> keys);
    IReadOnlyList<string> ListProjectKeys();
    /// <summary>project_key to jira_project_key of the projects that have a Jira key; the others are skipped by Jira code.</summary>
    IReadOnlyDictionary<string, string> ListJiraProjectKeys();
    IReadOnlyList<string> ListBuilderProjectKeys();
    AgentView Create(AgentWrite agent);
    AgentView? Update(long id, AgentWrite agent);
    bool SetEnabled(long id, bool enabled);
    bool SoftDelete(long id);
    /// <summary>
    /// Sets sort_order = index for each listed id in one transaction. Agents not listed follow in their previous
    /// order (sort_order, name, id). Throws, with nothing changed, on duplicate or unknown ids.
    /// </summary>
    Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default);
}

public sealed class AgentDefinitionRepository(IDbConnectionFactory connectionFactory) : IAgentDefinitionRepository
{
    private const string AgentColumns =
        "id, name, role, behavior, llm_provider, llm_model, enabled, created_at, updated_at, container, poll_interval_seconds, sort_order, all_projects";

    public IReadOnlyList<AgentView> List() => Load(null);

    public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null)
    {
        var result = new List<LlmModelView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT m.llm_provider, m.name, m.model, m.is_default, m.status FROM llm_models m " +
            "WHERE m.status = 'active' OR EXISTS (SELECT 1 FROM agent_definitions a WHERE a.id = @agentId " +
            "AND a.llm_provider = m.llm_provider " +
            "AND (a.llm_model = m.model OR (a.llm_model IS NULL AND m.is_default = 1))) " +
            "ORDER BY m.llm_provider, m.is_default DESC, m.sort_order, m.name");
        command.AddParameter("@agentId", includeAgentId ?? 0L);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new LlmModelView(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                Convert.ToInt64(reader.GetValue(3)) != 0, reader.GetString(4)));
        }

        return result;
    }

    // 0 is the "all agents" sentinel in Load, so nonpositive IDs must never reach it.
    public AgentView? Find(long id) => id > 0 ? Load(id).FirstOrDefault() : null;

    private List<AgentView> Load(long? id)
    {
        var agents = new List<(long Id, string Name, string Role, string Behavior, string Provider, string? Model,
            bool Enabled, DateTime Created, DateTime Updated, string? Container, int PollInterval, int? SortOrder,
            bool AllProjects)>();
        using (var command = connectionFactory.CreateCommand(
            $"SELECT {AgentColumns} FROM agent_definitions WHERE deleted_at IS NULL " +
            "AND (@id = 0 OR id = @id) ORDER BY sort_order IS NULL, sort_order, name, id"))
        {
            command.AddParameter("@id", id ?? 0L);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                agents.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    Convert.ToInt64(reader.GetValue(6)) != 0, reader.GetDateTime(7), reader.GetDateTime(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9), Convert.ToInt32(reader.GetValue(10)),
                    reader.IsDBNull(11) ? null : Convert.ToInt32(reader.GetValue(11)),
                    Convert.ToInt64(reader.GetValue(12)) != 0));
            }
        }

        var capabilities = new Dictionary<long, List<AgentCapabilityView>>();
        using (var command = connectionFactory.CreateCommand(
            "SELECT c.agent_id, c.capability, c.enabled FROM agent_capabilities c " +
            "JOIN agent_definitions a ON a.id = c.agent_id WHERE a.deleted_at IS NULL " +
            "AND (@id = 0 OR a.id = @id) ORDER BY c.agent_id, c.capability"))
        {
            command.AddParameter("@id", id ?? 0L);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                Add(capabilities, reader.GetInt64(0),
                    new AgentCapabilityView(reader.GetString(1), Convert.ToInt64(reader.GetValue(2)) != 0));
            }
        }

        var projects = new Dictionary<long, List<string>>();
        using (var command = connectionFactory.CreateCommand(
            "SELECT p.agent_id, p.project_key FROM agent_projects p " +
            "JOIN agent_definitions a ON a.id = p.agent_id WHERE a.deleted_at IS NULL " +
            "AND (@id = 0 OR a.id = @id) ORDER BY p.agent_id, p.project_key"))
        {
            command.AddParameter("@id", id ?? 0L);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                Add(projects, reader.GetInt64(0), reader.GetString(1));
            }
        }

        var nowUtc = DateTime.UtcNow;
        var statuses = new Dictionary<long, AgentStatusView>();
        using (var command = connectionFactory.CreateCommand(
            "SELECT s.agent_id, s.state, s.current_issue_key, s.current_capability, s.heartbeat_at, " +
            "s.last_error_at, s.last_error_capability, s.last_error_issue_key, s.last_error_message " +
            "FROM agent_definitions a LEFT JOIN agent_status s ON s.agent_id = a.id " +
            "WHERE a.deleted_at IS NULL AND s.agent_id IS NOT NULL AND (@id = 0 OR a.id = @id)"))
        {
            command.AddParameter("@id", id ?? 0L);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                statuses[reader.GetInt64(0)] = new AgentStatusView(
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    ReadLastError(reader, nowUtc));
            }
        }

        // AllProjects agents list every manager_projects key (resolved at read time, so new projects appear).
        var allKeys = agents.Any(a => a.AllProjects) ? ListProjectKeys() : null;

        return agents.Select(a => new AgentView(
            a.Id, a.Name, a.Role, a.Behavior, a.Provider, a.Model, a.Enabled, a.Created, a.Updated,
            capabilities.GetValueOrDefault(a.Id) ?? [],
            a.AllProjects ? allKeys! : projects.GetValueOrDefault(a.Id) ?? [],
            statuses.GetValueOrDefault(a.Id),
            a.Container, a.PollInterval, a.SortOrder, a.AllProjects)).ToList();
    }

    private static AgentLastErrorView? ReadLastError(IDataReader reader, DateTime nowUtc) =>
        AgentLastErrorView.From(
            reader.IsDBNull(5) ? null : reader.GetDateTime(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            nowUtc);

    private static void Add<T>(Dictionary<long, List<T>> map, long key, T value)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(value);
    }

    public bool NameExists(string name, long? excludeId)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT COUNT(*) FROM agent_definitions WHERE deleted_at IS NULL AND name = @name AND id <> @id");
        command.AddParameter("@name", name);
        command.AddParameter("@id", excludeId ?? 0L);
        using var reader = command.ExecuteReader();
        return reader.Read() && Convert.ToInt64(reader.GetValue(0)) > 0;
    }

    public IReadOnlyList<string> ListProjectKeys()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT project_key FROM manager_projects ORDER BY project_key");
        using var reader = command.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    // Projects builders actually pick up: enabled, non-deleted agents with the Builder capability enabled,
    // limited to keys present in manager_projects. Falls back to all manager_projects when no agent has
    // been explicitly configured as a builder. Builders with all_projects pick up every manager_projects key
    // (the result is the distinct sorted union). Definition
    // counts are not used because migrations seed a disabled 'aiAgent' with every capability off; an agent
    // whose Builder capability is on but which is disabled or has no projects still yields an empty list.
    public IReadOnlyDictionary<string, string> ListJiraProjectKeys()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT project_key, jira_project_key FROM manager_projects " +
            "WHERE jira_project_key IS NOT NULL AND jira_project_key <> '' ORDER BY project_key");
        using var reader = command.ExecuteReader();
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            keys[reader.GetString(0)] = reader.GetString(1);
        }

        return keys;
    }

    public IReadOnlyList<string> ListBuilderProjectKeys()
    {
        using (var count = connectionFactory.CreateCommand(
            "SELECT COUNT(*) FROM agent_capabilities c " +
            "JOIN agent_definitions a ON a.id = c.agent_id AND a.deleted_at IS NULL " +
            "WHERE c.capability = 'Builder' AND c.enabled = TRUE"))
        using (var countReader = count.ExecuteReader())
        {
            if (countReader.Read() && Convert.ToInt64(countReader.GetValue(0)) == 0)
            {
                return ListProjectKeys();
            }
        }

        var allProjects = false;
        using (var flag = connectionFactory.CreateCommand(
            "SELECT COUNT(*) FROM agent_definitions a " +
            "JOIN agent_capabilities c ON c.agent_id = a.id AND c.capability = 'Builder' AND c.enabled = TRUE " +
            "WHERE a.deleted_at IS NULL AND a.enabled = TRUE AND a.all_projects = TRUE"))
        using (var flagReader = flag.ExecuteReader())
        {
            allProjects = flagReader.Read() && Convert.ToInt64(flagReader.GetValue(0)) > 0;
        }

        if (allProjects)
        {
            return ListProjectKeys();
        }

        using var command = connectionFactory.CreateCommand(
            "SELECT DISTINCT p.project_key FROM agent_projects p " +
            "JOIN agent_definitions a ON a.id = p.agent_id AND a.deleted_at IS NULL AND a.enabled = TRUE " +
            "JOIN agent_capabilities c ON c.agent_id = a.id AND c.capability = 'Builder' AND c.enabled = TRUE " +
            "JOIN manager_projects m ON m.project_key = p.project_key " +
            "ORDER BY p.project_key");
        using var reader = command.ExecuteReader();
        var keys = new List<string>();
        while (reader.Read())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> keys)
    {
        if (keys.Count == 0)
        {
            return [];
        }

        var names = keys.Select((_, i) => $"@k{i}").ToArray();
        using var command = connectionFactory.CreateCommand(
            $"SELECT project_key FROM manager_projects WHERE project_key IN ({string.Join(", ", names)})");
        var index = 0;
        foreach (var key in keys)
        {
            command.AddParameter(names[index++], key);
        }

        using var reader = command.ExecuteReader();
        var found = new List<string>();
        while (reader.Read())
        {
            found.Add(reader.GetString(0));
        }

        return found;
    }

    public AgentView Create(AgentWrite agent)
    {
        long id = 0;
        InTransaction((connection, transaction) =>
        {
            // A new agent lists last: max existing sort_order + 1, or 0 when there are none.
            int sortOrder;
            using (var max = connection.CreateCommand())
            {
                max.Transaction = transaction;
                max.CommandText = "SELECT MAX(sort_order) FROM agent_definitions";
                var value = max.ExecuteScalar();
                sortOrder = value is null or DBNull ? 0 : Convert.ToInt32(value) + 1;
            }

            // An omitted poll interval is left out of the INSERT so the column default (30) applies.
            var withPoll = agent.PollIntervalSeconds is not null;
            Execute(connection, transaction,
                "INSERT INTO agent_definitions (name, role, behavior, llm_provider, llm_model, enabled, container, sort_order, all_projects" +
                (withPoll ? ", poll_interval_seconds" : "") + ") " +
                "VALUES (@name, @role, @behavior, @provider, @model, @enabled, @container, " + sortOrder + ", @allProjects" +
                (withPoll ? ", @poll" : "") + ")", agent);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT LAST_INSERT_ID()";
            id = Convert.ToInt64(command.ExecuteScalar());
            ReplaceChildren(connection, transaction, id, agent);
        }, SortOrderLock);
        return Find(id) ?? throw new InvalidOperationException("Could not read back the created agent.");
    }

    public AgentView? Update(long id, AgentWrite agent)
    {
        var updated = false;
        InTransaction((connection, transaction) =>
        {
            updated = Execute(connection, transaction,
                "UPDATE agent_definitions SET name = @name, role = @role, behavior = @behavior, " +
                "llm_provider = @provider, llm_model = @model, enabled = @enabled, container = @container, all_projects = @allProjects, " +
                "poll_interval_seconds = COALESCE(@poll, poll_interval_seconds) " +
                "WHERE id = @id AND deleted_at IS NULL", agent, id) > 0;
            if (updated)
            {
                ReplaceChildren(connection, transaction, id, agent);
            }
        });
        return updated ? Find(id) : null;
    }

    public bool SetEnabled(long id, bool enabled)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE agent_definitions SET enabled = @enabled WHERE id = @id AND deleted_at IS NULL");
        command.AddParameter("@enabled", enabled ? 1 : 0);
        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
        return Find(id) is not null;
    }

    public bool SoftDelete(long id)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE agent_definitions SET deleted_at = NOW(), enabled = FALSE WHERE id = @id AND deleted_at IS NULL");
        command.AddParameter("@id", id);
        return command.ExecuteNonQuery() > 0;
    }

    public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ids.Distinct().Count() != ids.Count)
        {
            throw new ArgumentException("The agent ids must be unique.", nameof(ids));
        }

        InTransaction((connection, transaction) =>
        {
            var current = new List<long>();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT id FROM agent_definitions WHERE deleted_at IS NULL " +
                    "ORDER BY sort_order IS NULL, sort_order, name, id FOR UPDATE";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    current.Add(reader.GetInt64(0));
                }
            }

            var known = current.ToHashSet();
            var unknown = ids.FirstOrDefault(id => !known.Contains(id));
            if (ids.Any(id => !known.Contains(id)))
            {
                throw new ArgumentException($"Unknown agent id {unknown}.", nameof(ids));
            }

            var listed = ids.ToHashSet();
            var order = ids.Concat(current.Where(id => !listed.Contains(id))).ToList();
            for (var index = 0; index < order.Count; index++)
            {
                NonQuery(connection, transaction, "UPDATE agent_definitions SET sort_order = @order WHERE id = @id",
                    ("@order", index), ("@id", order[index]));
            }
        });
        return Task.CompletedTask;
    }

    private const string SortOrderLock = "agent_definitions_sort_order";

    private void InTransaction(Action<IDbConnection, IDbTransaction> work, string? lockName = null)
    {
        using var connection = connectionFactory.CreateConnection();
        // DFCommonLib's MySQL connection is already open when created; opening it again throws.
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        // A named lock serializes work (e.g. sort_order allocation) across concurrent requests;
        // it is held until after commit so the next caller sees the committed rows.
        if (lockName is not null)
        {
            using var acquire = connection.CreateCommand();
            acquire.CommandText = "SELECT GET_LOCK(@lock, 30)";
            var parameter = acquire.CreateParameter();
            parameter.ParameterName = "@lock";
            parameter.Value = lockName;
            acquire.Parameters.Add(parameter);
            if (Convert.ToInt32(acquire.ExecuteScalar()) != 1)
            {
                throw new InvalidOperationException("Could not acquire the agent ordering lock.");
            }
        }

        try
        {
            using var transaction = connection.BeginTransaction();
            try
            {
                work(connection, transaction);
                transaction.Commit();
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        finally
        {
            if (lockName is not null)
            {
                using var release = connection.CreateCommand();
                release.CommandText = "SELECT RELEASE_LOCK(@lock)";
                var parameter = release.CreateParameter();
                parameter.ParameterName = "@lock";
                parameter.Value = lockName;
                release.Parameters.Add(parameter);
                release.ExecuteScalar();
            }
        }
    }

    private static int Execute(
        IDbConnection connection, IDbTransaction transaction, string sql, AgentWrite agent, long? id = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        Bind(command, "@name", agent.Name);
        Bind(command, "@role", agent.Role);
        Bind(command, "@behavior", agent.Behavior);
        Bind(command, "@provider", agent.LlmProvider);
        Bind(command, "@model", agent.LlmModel);
        Bind(command, "@enabled", agent.Enabled ? 1 : 0);
        Bind(command, "@container", agent.Container);
        Bind(command, "@allProjects", agent.AllProjects ? 1 : 0);
        if (agent.PollIntervalSeconds is not null || sql.StartsWith("UPDATE", StringComparison.Ordinal))
        {
            Bind(command, "@poll", agent.PollIntervalSeconds);
        }

        if (id is not null)
        {
            Bind(command, "@id", id.Value);
        }

        return command.ExecuteNonQuery();
    }

    private static void ReplaceChildren(IDbConnection connection, IDbTransaction transaction, long id, AgentWrite agent)
    {
        NonQuery(connection, transaction, "DELETE FROM agent_capabilities WHERE agent_id = @id", ("@id", id));
        NonQuery(connection, transaction, "DELETE FROM agent_projects WHERE agent_id = @id", ("@id", id));
        foreach (var capability in agent.Capabilities)
        {
            NonQuery(connection, transaction,
                "INSERT INTO agent_capabilities (agent_id, capability, enabled) VALUES (@id, @capability, @enabled)",
                ("@id", id), ("@capability", capability.Capability), ("@enabled", capability.Enabled ? 1 : 0));
        }

        if (agent.AllProjects)
        {
            // Keep agent_projects populated for all-projects agents: the aiagent runtime resolves
            // AgentContext.ProjectKeys exclusively from this table, so an empty set would poll nothing.
            NonQuery(connection, transaction,
                "INSERT INTO agent_projects (agent_id, project_key) SELECT @id, project_key FROM manager_projects",
                ("@id", id));
            return;
        }

        foreach (var project in agent.Projects)
        {
            NonQuery(connection, transaction,
                "INSERT INTO agent_projects (agent_id, project_key) VALUES (@id, @project)",
                ("@id", id), ("@project", project));
        }
    }

    private static void NonQuery(
        IDbConnection connection, IDbTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            Bind(command, name, value);
        }

        command.ExecuteNonQuery();
    }

    private static void Bind(IDbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
