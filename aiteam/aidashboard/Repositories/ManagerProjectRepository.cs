using System.Data;
using System.Data.Common;
using DFCommonLib.DataAccess;

namespace AiDashboard.Projects;

public sealed record ManagerProjectView(long Id, string JiraProjectKey, string TargetRepositoryUrl, bool AutoMerge);

public enum ProjectWriteStatus { Ok, NotFound, Duplicate, Referenced }

public sealed record ProjectWriteResult(ProjectWriteStatus Status, ManagerProjectView? Project = null);

public interface IManagerProjectRepository
{
    IReadOnlyList<ManagerProjectView> List();
    ProjectWriteResult Create(string key, string url, bool autoMerge);
    ProjectWriteResult Update(long id, string key, string url, bool autoMerge);
    ProjectWriteResult Delete(long id);
}

// Maintains the manager_projects table. The table is referenced by agent_projects (by key, no cascade)
// and by agent_plans (by id), so writes that would orphan those rows report Referenced.
public sealed class ManagerProjectRepository(IDbConnectionFactory connectionFactory) : IManagerProjectRepository
{
    public IReadOnlyList<ManagerProjectView> List()
    {
        var result = new List<ManagerProjectView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT id, jira_project_key, target_repository_url, auto_merge FROM manager_projects ORDER BY jira_project_key, id");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ManagerProjectView(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
        }

        return result;
    }

    public ProjectWriteResult Create(string key, string url, bool autoMerge)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                Run(connection, transaction,
                    "INSERT INTO manager_projects (jira_project_key, target_repository_url, auto_merge) VALUES (@key, @url, @autoMerge)",
                    ("@key", key), ("@url", url), ("@autoMerge", autoMerge));
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT LAST_INSERT_ID()";
                var id = Convert.ToInt64(command.ExecuteScalar());
                result = new(ProjectWriteStatus.Ok, new ManagerProjectView(id, key, url, autoMerge));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }

        return result;
    }

    public ProjectWriteResult Update(long id, string key, string url, bool autoMerge)
    {
        ProjectWriteResult result = new(ProjectWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                var oldKey = ScalarString(connection, transaction,
                    "SELECT jira_project_key FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
                if (oldKey is null)
                {
                    result = new(ProjectWriteStatus.NotFound);
                    return;
                }

                if (!string.Equals(oldKey, key, StringComparison.Ordinal) &&
                    Count(connection, transaction,
                        "SELECT COUNT(*) FROM agent_projects WHERE project_key = @key", ("@key", oldKey)) > 0)
                {
                    result = new(ProjectWriteStatus.Referenced);
                    return;
                }

                Run(connection, transaction,
                    "UPDATE manager_projects SET jira_project_key = @key, target_repository_url = @url, auto_merge = @autoMerge WHERE id = @id",
                    ("@key", key), ("@url", url), ("@autoMerge", autoMerge), ("@id", id));
                result = new(ProjectWriteStatus.Ok, new ManagerProjectView(id, key, url, autoMerge));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(ProjectWriteStatus.Duplicate);
        }
        catch (DbException ex) when (IsForeignKey(ex))
        {
            return new(ProjectWriteStatus.Referenced);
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
                var key = ScalarString(connection, transaction,
                    "SELECT jira_project_key FROM manager_projects WHERE id = @id FOR UPDATE", ("@id", id));
                if (key is null)
                {
                    result = new(ProjectWriteStatus.NotFound);
                    return;
                }

                var references =
                    Count(connection, transaction,
                        "SELECT COUNT(*) FROM agent_projects WHERE project_key = @key", ("@key", key)) +
                    Count(connection, transaction,
                        "SELECT COUNT(*) FROM agent_plans WHERE manager_project_id = @id", ("@id", id));
                if (references > 0)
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
