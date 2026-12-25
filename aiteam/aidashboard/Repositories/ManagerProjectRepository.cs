using System.Data;
using System.Data.Common;
using DFCommonLib.DataAccess;

namespace AiDashboard.Projects;

public sealed record ManagerProjectView(long Id, string ProjectKey, string? JiraProjectKey, string TargetRepositoryUrl, bool AutoMerge, bool ReviewEnabled, bool SubTaskReviewEnabled, string? WebsiteUrl);

public enum ProjectWriteStatus { Ok, NotFound, Duplicate, Referenced, Busy }

public sealed record ProjectWriteResult(ProjectWriteStatus Status, ManagerProjectView? Project = null);

public interface IManagerProjectRepository
{
    IReadOnlyList<ManagerProjectView> List();
    ProjectWriteResult Create(string projectKey, string? jiraProjectKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl);
    ProjectWriteResult Update(long id, string projectKey, string? jiraProjectKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl);
    ProjectWriteResult Rename(long id, string newKey);
    ProjectWriteResult Delete(long id);
}

// Maintains the manager_projects table. project_key is the identity (unique); it can be renamed
// (with a cascading rewrite of task keys) only while the system is paused and no run is in progress (DFAI-684); jira_project_key is optional
// and stored as an empty string when absent. Child tables keyed by project_key are removed by the database cascade;
// agent_plans is referenced by id, so deleting a project that still has plans reports Referenced.
public sealed class ManagerProjectRepository(IDbConnectionFactory connectionFactory) : IManagerProjectRepository
{
    public IReadOnlyList<ManagerProjectView> List()
    {
        var result = new List<ManagerProjectView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT id, project_key, jira_project_key, target_repository_url, auto_merge, review_enabled, subtask_review_enabled, website_url FROM manager_projects ORDER BY project_key, id");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ManagerProjectView(
                reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : NullIfEmpty(reader.GetString(2)),
                reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6),
                reader.IsDBNull(7) ? null : NullIfEmpty(reader.GetString(7))));
        }

        return result;
    }

    public ProjectWriteResult Create(string projectKey, string? jiraProjectKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                Run(connection, transaction,
                    "INSERT INTO manager_projects (project_key, jira_project_key, target_repository_url, auto_merge, review_enabled, subtask_review_enabled, website_url) VALUES (@key, @jiraKey, @url, @autoMerge, @reviewEnabled, @subTaskReviewEnabled, @websiteUrl)",
                    ("@key", projectKey), ("@jiraKey", jiraProjectKey ?? string.Empty), ("@url", url), ("@autoMerge", autoMerge),
                    ("@reviewEnabled", reviewEnabled), ("@subTaskReviewEnabled", subTaskReviewEnabled), ("@websiteUrl", (object?)websiteUrl ?? DBNull.Value));
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT LAST_INSERT_ID()";
                var id = Convert.ToInt64(command.ExecuteScalar());
                result = new(ProjectWriteStatus.Ok, new ManagerProjectView(id, projectKey, NullIfEmpty(jiraProjectKey), url, autoMerge, reviewEnabled, subTaskReviewEnabled, websiteUrl));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
    }

    public ProjectWriteResult Update(long id, string projectKey, string? jiraProjectKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                var existing = ScalarString(connection, transaction,
                    "SELECT project_key FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
                if (existing is null)
                {
                    result = new(ProjectWriteStatus.NotFound);
                    return;
                }

                if (!string.Equals(existing, projectKey, StringComparison.Ordinal))
                {
                    RenameCore(connection, transaction, id, projectKey, out var status);
                    if (status != ProjectWriteStatus.Ok)
                    {
                        result = new(status);
                        return;
                    }
                }

                Run(connection, transaction,
                    "UPDATE manager_projects SET jira_project_key = @jiraKey, target_repository_url = @url, auto_merge = @autoMerge, review_enabled = @reviewEnabled, subtask_review_enabled = @subTaskReviewEnabled, website_url = @websiteUrl WHERE id = @id",
                    ("@jiraKey", jiraProjectKey ?? string.Empty), ("@url", url), ("@autoMerge", autoMerge),
                    ("@reviewEnabled", reviewEnabled), ("@subTaskReviewEnabled", subTaskReviewEnabled), ("@websiteUrl", (object?)websiteUrl ?? DBNull.Value), ("@id", id));
                result = new(ProjectWriteStatus.Ok,
                    new ManagerProjectView(id, projectKey, NullIfEmpty(jiraProjectKey), url, autoMerge, reviewEnabled, subTaskReviewEnabled, websiteUrl));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
    }

    public ProjectWriteResult Rename(long id, string newKey)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                var view = RenameCore(connection, transaction, id, newKey, out var status);
                result = new(status, view);
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
    }

    // Patterns are safe to build by concatenation: keys are validated against ^[A-Z][A-Z0-9_]{0,63}$ and are always
    // passed as parameters. Nothing is written before the NotFound/Busy/Duplicate checks have passed.
    private static ManagerProjectView? RenameCore(
        IDbConnection connection, IDbTransaction transaction, long id, string newKey, out ProjectWriteStatus status)
    {
        var oldKey = ScalarString(connection, transaction,
            "SELECT project_key FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
        if (oldKey is null)
        {
            status = ProjectWriteStatus.NotFound;
            return null;
        }

        if (string.Equals(oldKey, newKey, StringComparison.Ordinal))
        {
            status = ProjectWriteStatus.Ok;
            return SelectView(connection, transaction, id);
        }

        var oldPattern = "^" + oldKey + "-[0-9]+$";
        // Runs may be recorded under the project's Jira key rather than the dashboard key.
        var jiraKey = ScalarString(connection, transaction,
            "SELECT jira_project_key FROM manager_projects WHERE id = @id", ("@id", id));
        var activePattern = !string.IsNullOrEmpty(jiraKey) && System.Text.RegularExpressions.Regex.IsMatch(jiraKey, "^[A-Za-z][A-Za-z0-9_]*$")
            ? "^(" + oldKey + "|" + jiraKey + ")-[0-9]+$"
            : oldPattern;
        var newPattern = "^" + newKey + "-[0-9]+$";

        // Lock the latest pause row for the whole transaction (locking read sees the latest committed state), so a
        // concurrent Resume must wait until the rename commits instead of letting agents start mid-rewrite.
        var latestPauseId = NullableLong(connection, transaction,
            "SELECT id FROM system_pause ORDER BY id DESC LIMIT 1 FOR UPDATE");
        var paused = latestPauseId is not null && Count(connection, transaction,
            "SELECT COUNT(*) FROM system_pause WHERE id = @pauseId AND resumed_at IS NULL",
            ("@pauseId", latestPauseId.Value)) == 1;
        // The row lock above does not stop agents from admitting runs (AgentHost reads the pause without it). An
        // agent only reports 'Paused' once it has observed the pause and its loops have ended, so any live instance
        // still 'Running' or 'ShuttingDown' (heartbeat within 90 s, the same liveness rule the agents use) could
        // still start a run on the old key; refuse until every live instance has settled into 'Paused'.
        if (!paused
            || Count(connection, transaction,
                "SELECT COUNT(*) FROM agent_instances WHERE state IN ('Running', 'ShuttingDown') " +
                "AND heartbeat_at >= NOW(6) - INTERVAL 90 SECOND") > 0
            || Count(connection, transaction,
                "SELECT COUNT(*) FROM agent_runs WHERE finished_at IS NULL AND issue_key REGEXP @activePattern",
                ("@activePattern", activePattern)) > 0)
        {
            status = ProjectWriteStatus.Busy;
            return null;
        }

        if (Count(connection, transaction,
                "SELECT COUNT(*) FROM manager_projects WHERE project_key = @new AND id <> @id",
                ("@new", newKey), ("@id", id)) > 0
            || Count(connection, transaction,
                "SELECT COUNT(*) FROM agent_tasks WHERE task_key REGEXP @newPattern", ("@newPattern", newPattern)) > 0)
        {
            status = ProjectWriteStatus.Duplicate;
            return null;
        }

        // The foreign-key cascade updates agent_projects and agent_tasks.project_key.
        Run(connection, transaction, "UPDATE manager_projects SET project_key = @new WHERE id = @id",
            ("@new", newKey), ("@id", id));

        // project_key is independent of jira_project_key. agent_plans.jira_key and agent_pull_requests.jira_key hold
        // Jira issue identifiers and are never rewritten. agent_runs.issue_key is rewritten only when it refers to a
        // purely local task (agent_tasks.jira_key IS NULL); Jira-backed task keys mirror the Jira key and stay as is.
        // agent_tasks is updated last so agent_runs can still be matched against the old task keys.
        Run(connection, transaction,
            "UPDATE agent_runs SET issue_key = CONCAT(@new, SUBSTRING(issue_key, CHAR_LENGTH(@old) + 1)) " +
            "WHERE issue_key REGEXP @oldPattern " +
            "AND issue_key IN (SELECT task_key FROM agent_tasks WHERE jira_key IS NULL AND task_key REGEXP @oldPattern)",
            ("@new", newKey), ("@old", oldKey), ("@oldPattern", oldPattern));

        Run(connection, transaction,
            "UPDATE agent_tasks SET task_key = CONCAT(@new, SUBSTRING(task_key, CHAR_LENGTH(@old) + 1)) WHERE task_key REGEXP @oldPattern",
            ("@new", newKey), ("@old", oldKey), ("@oldPattern", oldPattern));

        var oldCounter = NullableLong(connection, transaction,
            "SELECT last_number FROM task_key_counters WHERE project_key = @key FOR UPDATE", ("@key", oldKey));
        if (oldCounter is not null)
        {
            Run(connection, transaction,
                "INSERT INTO task_key_counters (project_key, last_number) VALUES (@new, @last) " +
                "ON DUPLICATE KEY UPDATE last_number = GREATEST(last_number, VALUES(last_number))",
                ("@new", newKey), ("@last", oldCounter.Value));
            Run(connection, transaction, "DELETE FROM task_key_counters WHERE project_key = @key", ("@key", oldKey));
        }

        status = ProjectWriteStatus.Ok;
        return SelectView(connection, transaction, id);
    }

    private static ManagerProjectView? SelectView(IDbConnection connection, IDbTransaction transaction, long id)
    {
        using var command = Build(connection, transaction,
            "SELECT id, project_key, jira_project_key, target_repository_url, auto_merge, review_enabled, subtask_review_enabled, website_url FROM manager_projects WHERE id = @id",
            [("@id", id)]);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ManagerProjectView(
            reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : NullIfEmpty(reader.GetString(2)),
            reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.IsDBNull(7) ? null : NullIfEmpty(reader.GetString(7)));
    }

    private static long? NullableLong(
        IDbConnection connection, IDbTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = Build(connection, transaction, sql, values);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    public ProjectWriteResult Delete(long id)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                var exists = Count(connection, transaction,
                    "SELECT COUNT(*) FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
                if (exists == 0)
                {
                    result = new(ProjectWriteStatus.NotFound);
                    return;
                }

                if (Count(connection, transaction,
                        "SELECT COUNT(*) FROM agent_plans WHERE manager_project_id = @id", ("@id", id)) > 0)
                {
                    result = new(ProjectWriteStatus.Referenced);
                    return;
                }

                Run(connection, transaction, "DELETE FROM manager_projects WHERE id = @id", ("@id", id));
            });
        }
        catch (DbException ex) when (IsForeignKey(ex))
        {
            return new(ProjectWriteStatus.Referenced);
        }

        return result;
    }

    // MySQL error 1062 (duplicate entry) / 1451, 1452 (foreign key); matched by message to avoid a provider dependency.
    private static bool IsDuplicate(DbException ex) =>
        ex.ErrorCode == 1062 || ex.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase);

    private static bool IsForeignKey(DbException ex) =>
        ex.Message.Contains("foreign key constraint", StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private void InTransaction(Action<IDbConnection, IDbTransaction> work)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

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

    private static IDbCommand Build(
        IDbConnection connection, IDbTransaction transaction, string sql, (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static void Run(
        IDbConnection connection, IDbTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = Build(connection, transaction, sql, values);
        command.ExecuteNonQuery();
    }

    private static long Count(
        IDbConnection connection, IDbTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = Build(connection, transaction, sql, values);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static string? ScalarString(
        IDbConnection connection, IDbTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = Build(connection, transaction, sql, values);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }
}
