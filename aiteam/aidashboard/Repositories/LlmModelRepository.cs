using System.Data;
using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public sealed record LlmModelAgentRef(long Id, string Name);

public sealed record LlmModelItem(
    long Id, string Provider, string Name, string Model, bool IsDefault, int SortOrder, string Status,
    IReadOnlyList<LlmModelAgentRef> Agents)
{
    public int AgentCount => Agents.Count;
}

/// <summary>Thrown by <see cref="ILlmModelRepository.Update"/> when state changed after the caller's guards passed.</summary>
public sealed class LlmModelConflictException(string message) : InvalidOperationException(message);

public sealed record LlmModelWrite(string Provider, string Name, string Model, int SortOrder, string Status);

public interface ILlmModelRepository
{
    IReadOnlyList<LlmModelItem> List();
    LlmModelItem? Find(long id);

    /// <summary>Agents (not deleted) whose llm_model equals <paramref name="model"/> for the provider.</summary>
    IReadOnlyList<LlmModelAgentRef> AgentsUsing(string provider, string model);

    /// <summary>Inserts a row. The first row of a provider becomes its default. Duplicates throw a DbException.</summary>
    LlmModelItem Create(LlmModelWrite model);

    LlmModelItem? Update(long id, LlmModelWrite model);
    /// <summary>
    /// Deletes atomically after revalidating, under a row lock, that the model is not the default and not used by
    /// agents. Throws <see cref="LlmModelConflictException"/> when a guard fails; false when the row is missing.
    /// </summary>
    bool Delete(long id);

    /// <summary>
    /// In one transaction clears the provider's old default and sets the new one. False when the row is missing
    /// or not active (nothing changes).
    /// </summary>
    bool SetDefault(long id);
}

/// <summary>Maintains <c>llm_models</c> (dbmigration <c>LlmModels</c>).</summary>
public sealed class LlmModelRepository(IDbConnectionFactory connectionFactory) : ILlmModelRepository
{
    private const string Columns = "id, llm_provider, name, model, is_default, sort_order, status";

    public IReadOnlyList<LlmModelItem> List()
    {
        var rows = Load(null);
        var usage = new Dictionary<(string, string), List<LlmModelAgentRef>>();
        using (var command = connectionFactory.CreateCommand(
            "SELECT id, name, llm_provider, llm_model FROM agent_definitions " +
            "WHERE deleted_at IS NULL ORDER BY name, id"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var provider = reader.GetString(2);
                // A NULL llm_model follows the provider's default row.
                var model = reader.IsDBNull(3)
                    ? rows.FirstOrDefault(r => r.IsDefault && r.Provider == provider && r.Status == "active")?.Model
                    : reader.GetString(3);
                if (model is null)
                {
                    continue;
                }

                var key = (provider, model);
                if (!usage.TryGetValue(key, out var list))
                {
                    usage[key] = list = [];
                }

                list.Add(new LlmModelAgentRef(reader.GetInt64(0), reader.GetString(1)));
            }
        }

        return rows.Select(r => r with
        {
            Agents = usage.TryGetValue((r.Provider, r.Model), out var list) ? list : []
        }).ToList();
    }

    public LlmModelItem? Find(long id)
    {
        if (id <= 0)
        {
            return null;
        }

        var row = Load(id).FirstOrDefault();
        return row is null ? null : row with { Agents = AgentsUsing(row.Provider, row.Model) };
    }

    public IReadOnlyList<LlmModelAgentRef> AgentsUsing(string provider, string model)
    {
        var result = new List<LlmModelAgentRef>();
        using var command = connectionFactory.CreateCommand(
            "SELECT id, name FROM agent_definitions WHERE deleted_at IS NULL " +
            "AND llm_provider = @provider AND (llm_model = @model OR (llm_model IS NULL AND @model = " +
            "(SELECT model FROM llm_models WHERE llm_provider = @provider AND is_default = 1 " +
            "AND status = 'active' LIMIT 1))) ORDER BY name, id");
        command.AddParameter("@provider", provider);
        command.AddParameter("@model", model);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new LlmModelAgentRef(reader.GetInt64(0), reader.GetString(1)));
        }

        return result;
    }

    public LlmModelItem Create(LlmModelWrite model)
    {
        long id = 0;
        InTransaction((connection, transaction) =>
        {
            // The first active row of a provider becomes its default; non-active rows never do.
            var count = Convert.ToInt64(Scalar(connection, transaction,
                "SELECT COUNT(*) FROM llm_models WHERE llm_provider = @provider AND is_default = 1 AND status = 'active'",
                ("@provider", model.Provider)));
            var makeDefault = count == 0 && string.Equals(model.Status, "active", StringComparison.Ordinal);
            Run(connection, transaction,
                "INSERT INTO llm_models (llm_provider, name, model, is_default, sort_order, status) " +
                "VALUES (@provider, @name, @model, @isDefault, @sort, @status)",
                ("@provider", model.Provider), ("@name", model.Name), ("@model", model.Model),
                ("@isDefault", makeDefault ? 1 : 0), ("@sort", model.SortOrder), ("@status", model.Status));
            id = Convert.ToInt64(Scalar(connection, transaction, "SELECT LAST_INSERT_ID()"));
        }, ProviderLockName(model.Provider));
        return Find(id) ?? throw new InvalidOperationException("Could not read back the created model.");
    }

    public LlmModelItem? Update(long id, LlmModelWrite model)
    {
        var updated = false;
        InTransaction((connection, transaction) =>
        {
            // Lock the row (serializes with SetDefault) and revalidate the endpoint's guards inside the transaction.
            using (var check = Build(connection, transaction,
                "SELECT llm_provider, model, is_default FROM llm_models WHERE id = @id FOR UPDATE", [("@id", id)]))
            using (var reader = check.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return;
                }

                var oldProvider = reader.GetString(0);
                var oldModel = reader.GetString(1);
                var isDefault = Convert.ToInt64(reader.GetValue(2)) != 0;
                reader.Close();

                var identityChanged = oldProvider != model.Provider || oldModel != model.Model;
                if (isDefault && (identityChanged || !string.Equals(model.Status, "active", StringComparison.Ordinal)))
                {
                    throw new LlmModelConflictException("The default model cannot be changed or deactivated.");
                }

                if (identityChanged)
                {
                    var used = Convert.ToInt64(Scalar(connection, transaction,
                        "SELECT COUNT(*) FROM agent_definitions WHERE deleted_at IS NULL " +
                        "AND llm_provider = @provider AND llm_model = @model",
                        ("@provider", oldProvider), ("@model", oldModel)));
                    if (used > 0)
                    {
                        throw new LlmModelConflictException("The model is referenced by agents.");
                    }
                }
            }

            updated = Run(connection, transaction,
                "UPDATE llm_models SET llm_provider = @provider, name = @name, model = @model, " +
                "sort_order = @sort, status = @status WHERE id = @id",
                ("@provider", model.Provider), ("@name", model.Name), ("@model", model.Model),
                ("@sort", model.SortOrder), ("@status", model.Status), ("@id", id)) > 0;
        });
        return updated ? Find(id) : null;
    }

    public bool Delete(long id)
    {
        var deleted = false;
        InTransaction((connection, transaction) =>
        {
            // Lock the row (serializes with SetDefault/Update) and revalidate the protection checks atomically.
            string provider, model;
            bool isDefault;
            using (var check = Build(connection, transaction,
                "SELECT llm_provider, model, is_default FROM llm_models WHERE id = @id FOR UPDATE", [("@id", id)]))
            using (var reader = check.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return;
                }

                provider = reader.GetString(0);
                model = reader.GetString(1);
                isDefault = Convert.ToInt64(reader.GetValue(2)) != 0;
            }

            if (isDefault)
            {
                throw new LlmModelConflictException("The default model cannot be deleted.");
            }

            // Shared lock on the referencing agent rows so a concurrent agent update waits for this transaction.
            var used = Convert.ToInt64(Scalar(connection, transaction,
                "SELECT COUNT(*) FROM agent_definitions WHERE deleted_at IS NULL " +
                "AND llm_provider = @provider AND llm_model = @model LOCK IN SHARE MODE",
                ("@provider", provider), ("@model", model)));
            if (used > 0)
            {
                throw new LlmModelConflictException("The model is referenced by agents.");
            }

            deleted = Run(connection, transaction, "DELETE FROM llm_models WHERE id = @id", ("@id", id)) > 0;
        });
        return deleted;
    }

    public bool SetDefault(long id)
    {
        var ok = false;
        InTransaction((connection, transaction) =>
        {
            var provider = Scalar(connection, transaction,
                "SELECT llm_provider FROM llm_models WHERE id = @id AND status = 'active' FOR UPDATE", ("@id", id));
            if (provider is null || provider is DBNull)
            {
                return;
            }

            Run(connection, transaction,
                "UPDATE llm_models SET is_default = 0 WHERE llm_provider = @provider AND id <> @id",
                ("@provider", provider.ToString()!), ("@id", id));
            Run(connection, transaction, "UPDATE llm_models SET is_default = 1 WHERE id = @id", ("@id", id));
            ok = true;
        });
        return ok;
    }

    private List<LlmModelItem> Load(long? id)
    {
        var result = new List<LlmModelItem>();
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} FROM llm_models WHERE (@id = 0 OR id = @id) " +
            "ORDER BY llm_provider, is_default DESC, sort_order, name");
        command.AddParameter("@id", id ?? 0L);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new LlmModelItem(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), Convert.ToInt64(reader.GetValue(4)) != 0, Convert.ToInt32(reader.GetValue(5)),
                reader.GetString(6), []));
        }

        return result;
    }

    private static int Run(IDbConnection connection, IDbTransaction transaction, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = Build(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(IDbConnection connection, IDbTransaction transaction, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = Build(connection, transaction, sql, parameters);
        return command.ExecuteScalar();
    }

    private static IDbCommand Build(IDbConnection connection, IDbTransaction transaction, string sql,
        (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction. When <paramref name="lockName"/> is given, a MySQL named lock
    /// is held from before the transaction starts until after it ends, serializing concurrent callers (a row lock
    /// cannot do this for an empty provider, since there is no row or unique key to lock).
    /// </summary>
    private void InTransaction(Action<IDbConnection, IDbTransaction> work, string? lockName = null)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        var locked = false;
        try
        {
            if (lockName is not null)
            {
                var got = Scalar(connection, null!, "SELECT GET_LOCK(@name, 30)", ("@name", lockName));
                if (got is null || got is DBNull || Convert.ToInt64(got) != 1)
                {
                    throw new InvalidOperationException("Could not obtain the llm_models creation lock.");
                }

                locked = true;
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
        finally
        {
            if (locked)
            {
                Scalar(connection, null!, "SELECT RELEASE_LOCK(@name)", ("@name", lockName!));
            }
        }
    }

    private static string ProviderLockName(string provider) =>
        "llm_models:" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(provider)))[..32];
}
