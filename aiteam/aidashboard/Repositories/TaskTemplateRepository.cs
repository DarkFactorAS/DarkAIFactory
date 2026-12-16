using System.Data;
using System.Data.Common;
using DFCommonLib.DataAccess;

namespace AiDashboard.Templates;

public sealed record TaskTemplateView(long Id, string Name, string Description, string Mode);

public enum TemplateWriteStatus { Ok, NotFound, Duplicate }

public sealed record TemplateWriteResult(TemplateWriteStatus Status, TaskTemplateView? Template = null);

public interface ITaskTemplateRepository
{
    IReadOnlyList<TaskTemplateView> List();
    TemplateWriteResult Create(string name, string description, string mode);
    TemplateWriteResult Update(long id, string name, string description, string mode);
    TemplateWriteResult Delete(long id);
}

// Maintains the global task_templates table. The name is unique ignoring case (database collation).
public sealed class TaskTemplateRepository(IDbConnectionFactory connectionFactory) : ITaskTemplateRepository
{
    public IReadOnlyList<TaskTemplateView> List()
    {
        var result = new List<TaskTemplateView>();
        using var command = connectionFactory.CreateCommand(
            "SELECT id, name, description, mode FROM task_templates ORDER BY name, id");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new TaskTemplateView(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }

        return result;
    }

    public TemplateWriteResult Create(string name, string description, string mode)
    {
        TemplateWriteResult result = new(TemplateWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                Run(connection, transaction,
                    "INSERT INTO task_templates (name, description, mode) VALUES (@name, @description, @mode)",
                    ("@name", name), ("@description", description), ("@mode", mode));
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "SELECT LAST_INSERT_ID()";
                var id = Convert.ToInt64(command.ExecuteScalar());
                result = new(TemplateWriteStatus.Ok, new TaskTemplateView(id, name, description, mode));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(TemplateWriteStatus.Duplicate);
        }

        return result;
    }

    public TemplateWriteResult Update(long id, string name, string description, string mode)
    {
        TemplateWriteResult result = new(TemplateWriteStatus.Ok);
        try
        {
            InTransaction((connection, transaction) =>
            {
                if (Count(connection, transaction, "SELECT COUNT(*) FROM task_templates WHERE id = @id FOR UPDATE", ("@id", id)) == 0)
                {
                    result = new(TemplateWriteStatus.NotFound);
                    return;
                }

                Run(connection, transaction,
                    "UPDATE task_templates SET name = @name, description = @description, mode = @mode WHERE id = @id",
                    ("@name", name), ("@description", description), ("@mode", mode), ("@id", id));
                result = new(TemplateWriteStatus.Ok, new TaskTemplateView(id, name, description, mode));
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(TemplateWriteStatus.Duplicate);
        }

        return result;
    }

    public TemplateWriteResult Delete(long id)
    {
        TemplateWriteResult result = new(TemplateWriteStatus.Ok);
        InTransaction((connection, transaction) =>
        {
            if (Count(connection, transaction, "SELECT COUNT(*) FROM task_templates WHERE id = @id FOR UPDATE", ("@id", id)) == 0)
            {
                result = new(TemplateWriteStatus.NotFound);
                return;
            }

            Run(connection, transaction, "DELETE FROM task_templates WHERE id = @id", ("@id", id));
        });
        return result;
    }

    // MySQL error 1062 (duplicate entry); matched by message to avoid a provider dependency.
    private static bool IsDuplicate(DbException ex) =>
        ex.ErrorCode == 1062 || ex.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase);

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
}
