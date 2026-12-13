using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

/// <summary>A stored plan; <see cref="RequirementsHash"/> is the fingerprint of the requirements it was made for.</summary>
public sealed record AgentPlan(
    long AgentId, long ManagerProjectId, string JiraKey, string Plan, bool PostedToJira,
    string? RequirementsHash = null, string? SourceUpdated = null);

public interface IAgentPlanRepository
{
    AgentPlan? Get(long agentId, string jiraKey);

    /// <summary>Most recent posted, non-empty plan for the issue and requirements hash, made by any agent.</summary>
    AgentPlan? FindPostedForIssue(string jiraKey, string requirementsHash);

    /// <summary>Inserts or replaces the plan; a (re)saved plan is not posted to Jira yet.</summary>
    void Save(AgentPlan plan);

    void MarkPostedToJira(long agentId, string jiraKey, string requirementsHash);

    void ReplacePlan(long agentId, string jiraKey, string requirementsHash, string plan);

    void RebindProject(long agentId, string jiraKey, long managerProjectId);

    /// <summary>
    /// Records that the issue needed human approval or clarification (DFAI-272). Sticky: never cleared.
    /// Does nothing when the agent has no plan row for the issue.
    /// </summary>
    void MarkHumanGated(long agentId, string jiraKey, string reason);

    /// <summary>
    /// True when any agent's plan for the issue was ever gated, false when all rows are ungated, and null when the
    /// issue has no plan row. Callers must treat null as gated (fail closed).
    /// </summary>
    bool? IsHumanGated(string jiraKey);

    /// <summary>True when the issue is a master task: its stored plan is a 'split' decision that created sub-tasks.</summary>
    bool HasSubTasks(string jiraKey) => false;
}

/// <summary>agent_plans.</summary>
public sealed class AgentPlanRepository(IDbConnectionFactory connectionFactory) : IAgentPlanRepository
{
    public AgentPlan? Get(long agentId, string jiraKey)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `agent_id`, `manager_project_id`, `jira_key`, `plan`, `posted_to_jira`, " +
            "`requirements_hash`, `source_updated` " +
            "FROM `agent_plans` WHERE `agent_id` = @agent_id AND `jira_key` = @jira_key");
        command.AddParameter("@agent_id", agentId);
        command.AddParameter("@jira_key", jiraKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    public AgentPlan? FindPostedForIssue(string jiraKey, string requirementsHash)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `agent_id`, `manager_project_id`, `jira_key`, `plan`, `posted_to_jira`, " +
            "`requirements_hash`, `source_updated` " +
            "FROM `agent_plans` WHERE `jira_key` = @jira_key AND `posted_to_jira` = 1 " +
            "AND `requirements_hash` = @requirements_hash AND `plan` <> '' " +
            "ORDER BY `created` DESC, `id` DESC LIMIT 1");
        command.AddParameter("@jira_key", jiraKey);
        command.AddParameter("@requirements_hash", requirementsHash);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    private static AgentPlan Map(System.Data.IDataRecord reader) =>
        new(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
            reader.GetBoolean(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));

    public void Save(AgentPlan plan)
    {
        using var command = connectionFactory.CreateCommand(
            "INSERT INTO `agent_plans` (`agent_id`, `manager_project_id`, `jira_key`, `plan`, `posted_to_jira`, " +
            "`requirements_hash`, `source_updated`, `human_gated`) " +
            "VALUES (@agent_id, @project_id, @jira_key, @plan, @posted, @requirements_hash, @source_updated, 0) " +
            "ON DUPLICATE KEY UPDATE `manager_project_id` = VALUES(`manager_project_id`), " +
            "`plan` = VALUES(`plan`), `posted_to_jira` = VALUES(`posted_to_jira`), " +
            "`requirements_hash` = VALUES(`requirements_hash`), `source_updated` = VALUES(`source_updated`), " +
            "`created` = CURRENT_TIMESTAMP"); // human_gated is deliberately not updated: it is sticky.
        command.AddParameter("@agent_id", plan.AgentId);
        command.AddParameter("@project_id", plan.ManagerProjectId);
        command.AddParameter("@jira_key", plan.JiraKey);
        command.AddParameter("@plan", plan.Plan);
        // posted_to_jira is a TINYINT; a bool parameter is sent as 'True'/'False', which strict MariaDB rejects.
        command.AddParameter("@posted", plan.PostedToJira ? 1 : 0);
        command.AddParameter("@requirements_hash", plan.RequirementsHash);
        command.AddParameter("@source_updated", plan.SourceUpdated);
        command.ExecuteNonQuery();
    }

    public void MarkPostedToJira(long agentId, string jiraKey, string requirementsHash)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_plans` SET `posted_to_jira` = 1 WHERE `agent_id` = @agent_id " +
            "AND `jira_key` = @jira_key AND `requirements_hash` = @requirements_hash");
        command.AddParameter("@agent_id", agentId);
        command.AddParameter("@jira_key", jiraKey);
        command.AddParameter("@requirements_hash", requirementsHash);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException($"Could not mark the saved plan for {jiraKey} as posted to Jira.");
        }
    }

    public void ReplacePlan(long agentId, string jiraKey, string requirementsHash, string plan)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_plans` SET `plan` = @plan WHERE `agent_id` = @agent_id " +
            "AND `jira_key` = @jira_key AND `requirements_hash` = @requirements_hash");
        command.AddParameter("@plan", plan);
        command.AddParameter("@agent_id", agentId);
        command.AddParameter("@jira_key", jiraKey);
        command.AddParameter("@requirements_hash", requirementsHash);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException($"Could not update the saved plan for {jiraKey}.");
        }
    }

    public void RebindProject(long agentId, string jiraKey, long managerProjectId)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_plans` SET `manager_project_id` = @project_id " +
            "WHERE `agent_id` = @agent_id AND `jira_key` = @jira_key");
        command.AddParameter("@project_id", managerProjectId);
        command.AddParameter("@agent_id", agentId);
        command.AddParameter("@jira_key", jiraKey);
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException($"Could not rebind the plan for {jiraKey} to project {managerProjectId}.");
        }
    }

    public void MarkHumanGated(long agentId, string jiraKey, string reason)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_plans` SET `human_gated` = 1, " +
            "`human_gated_reason` = COALESCE(`human_gated_reason`, @reason) " +
            "WHERE `agent_id` = @agent_id AND `jira_key` = @jira_key");
        command.AddParameter("@reason", reason);
        command.AddParameter("@agent_id", agentId);
        command.AddParameter("@jira_key", jiraKey);
        command.ExecuteNonQuery();
    }

    public bool? IsHumanGated(string jiraKey)
    {
        // Driven from agent_definitions so each agent_plans probe hits uq_agent_plans_agent_jira_key
        // (agent_id, jira_key) instead of scanning every plan row. The agent_id FK guarantees no plan row is skipped.
        using var command = connectionFactory.CreateCommand(
            "SELECT COUNT(`p`.`id`), COALESCE(MAX(`p`.`human_gated`), 1) " +
            "FROM `agent_definitions` `d` " +
            "STRAIGHT_JOIN `agent_plans` `p` ON `p`.`agent_id` = `d`.`id` AND `p`.`jira_key` = @jira_key");
        command.AddParameter("@jira_key", jiraKey);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || Convert.ToInt64(reader.GetValue(0)) == 0)
        {
            return null;
        }

        return Convert.ToInt64(reader.GetValue(1)) != 0;
    }

    public bool HasSubTasks(string jiraKey)
    {
        var marker = AiAgent.Capabilities.Planning.TriageResult.MarkerFor(AiAgent.Capabilities.Planning.TriageDecision.Split);
        using var command = connectionFactory.CreateCommand(
            "SELECT COUNT(*) FROM `agent_plans` WHERE `jira_key` = @jira_key AND LEFT(`plan`, @length) = @marker");
        command.AddParameter("@jira_key", jiraKey);
        command.AddParameter("@length", marker.Length);
        command.AddParameter("@marker", marker);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
