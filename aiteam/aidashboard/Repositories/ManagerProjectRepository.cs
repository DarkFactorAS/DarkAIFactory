using System.Data;
using System.Data.Common;
using DFCommonLib.DataAccess;

namespace AiDashboard.Projects;

public sealed record ManagerProjectView(long Id, string ProjectKey, string? JiraProjectKey, string TargetRepositoryUrl, bool AutoMerge, string? WebsiteUrl);

public enum ProjectWriteStatus { Ok, NotFound, Duplicate, Referenced, KeyChanged }

public sealed record ProjectWriteResult(ProjectWriteStatus Status, ManagerProjectView? Project = null);

public interface IManagerProjectRepository
{
    IReadOnlyList<ManagerProjectView> List();
    ProjectWriteResult Create(string projectKey, string? jiraProjectKey, string url, bool autoMerge, string? websiteUrl);
    ProjectWriteResult Update(long id, string projectKey, string? jiraProjectKey, string url, bool autoMerge, string? websiteUrl);
    ProjectWriteResult Delete(long id);
}

// Maintains the manager_projects table. project_key is the identity (unique, immutable); jira_project_key is optional
// and stored as an empty string when absent. Child tables keyed by project_key are removed by the database cascade;
// agent_plans is referenced by id, so deleting a project that still has plans reports Referenced.
public sealed class ManagerProjectRepository(IDbConnectionFactory connectionFactory) : IManagerProjectRepository
{
    public IReadOnlyList<ManagerProjectView> List()
    {
        var result = new List<ManagerProjectView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT id, project_key, jira_project_key, target_repository_url, auto_merge, website_url FROM manager_projects ORDER BY project_key, id");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ManagerProjectView(
                reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : NullIfEmpty(reader.GetString(2)),
                reader.GetString(3), reader.GetBoolean(4),
                reader.IsDBNull(5) ? null : NullIfEmpty(reader.GetString(5))));
        }

        return result;
    }

    public ProjectWriteResult Create(string projectKey, string? jiraProjectKey, string url, bool autoMerge, string? websiteUrl)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                Run(connection, transaction,
                    "INSERT INTO manager_projects (project_key, jira_project_key, target_repository_url, auto_merge, website_url) VALUES (@key, @jiraKey, @url, @autoMerge, @websiteUrl)",
                    ("@key", projectKey), ("@jiraKey", jiraProjectKey ?? string.Empty), ("@url", url), ("@autoMerge", autoMerge),
                    ("@websiteUrl", (object?)websiteUrl ?? DBNull.Value));
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT LAST_INSERT_ID()";
                var id = Convert.ToInt64(command.ExecuteScalar());
                result = new(ProjectWriteStatus.Ok, new ManagerProjectView(id, projectKey, NullIfEmpty(jiraProjectKey), url, autoMerge, websiteUrl));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
    }

    public ProjectWriteResult Update(long id, string projectKey, string? jiraProjectKey, string url, bool autoMerge, string? websiteUrl)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                var oldKey = ScalarString(connection, transaction,
                    "SELECT project_key FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
                if (oldKey is null)
                {
                    result = new(ProjectWriteStatus.NotFound);
                    return;
                }

                if (!string.Equals(oldKey, projectKey, StringComparison.Ordinal))
                {
                    result = new(ProjectWriteStatus.KeyChanged);
                    return;
                }

                Run(connection, transaction,
                    "UPDATE manager_projects SET jira_project_key = @jiraKey, target_repository_url = @url, auto_merge = @autoMerge, website_url = @websiteUrl WHERE id = @id",
                    ("@jiraKey", jiraProjectKey ?? string.Empty), ("@url", url), ("@autoMerge", autoMerge),
                    ("@websiteUrl", (object?)websiteUrl ?? DBNull.Value), ("@id", id));
                result = new(ProjectWriteStatus.Ok,
                    new ManagerProjectView(id, projectKey, NullIfEmpty(jiraProjectKey), url, autoMerge, websiteUrl));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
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
