using System.Data.Common;
using AiTeam.Rules;
using DFCommonLib.DataAccess;

namespace AiDashboard.Rules;

public sealed record CapabilityRuleView(long Id, string RuleKey, int SortOrder, string RuleText, bool Enabled);

public sealed record CapabilityRulesetView(
    string Name, string Capability, string Description, bool Enabled, IReadOnlyList<CapabilityRuleView> Rules);

public sealed record CapabilityRuleInput(string RuleKey, int SortOrder, string RuleText, bool Enabled);

public enum RuleWriteStatus { Ok, NotFound, Duplicate, Mismatch, BudgetExceeded }

public sealed record RuleReorderResult(RuleWriteStatus Status, IReadOnlyList<CapabilityRuleView>? Rules = null);

public sealed record RuleWriteResult(RuleWriteStatus Status, CapabilityRuleView? Rule = null);

public interface ICapabilityRuleRepository
{
    IReadOnlyList<CapabilityRulesetView> List();
    bool SetRulesetEnabled(string name, bool enabled);
    RuleWriteResult Create(string ruleset, CapabilityRuleInput rule);
    RuleWriteResult Update(long id, CapabilityRuleInput rule);
    bool Delete(long id);

    /// <summary>Turns one rule on or off without touching its key, order or text. False when the rule does not exist.</summary>
    bool SetRuleEnabled(long id, bool enabled);

    /// <summary>
    /// Puts the rules of a ruleset in the given order and renumbers them 10, 20, 30, ... in one transaction.
    /// <paramref name="ruleIds"/> must name every rule of the ruleset exactly once, otherwise nothing changes
    /// (Mismatch: the list in the browser is stale).
    /// </summary>
    RuleReorderResult Reorder(string ruleset, IReadOnlyList<long> ruleIds);
}

/// <summary>
/// Maintains <c>capability_rules</c> and the <c>enabled</c> flag of <c>capability_rulesets</c> (created by dbmigration
/// <c>CapabilityRules</c>). Rulesets themselves are fixed: aiagent looks them up by name, so they are never created,
/// renamed or deleted here. aiagent reloads the rules every agent cycle.
/// </summary>
public sealed class CapabilityRuleRepository(IDbConnectionFactory connectionFactory) : ICapabilityRuleRepository
{
    public IReadOnlyList<CapabilityRulesetView> List()
    {
        var rules = new Dictionary<string, List<CapabilityRuleView>>(StringComparer.OrdinalIgnoreCase);
        using (var command = connectionFactory.CreateCommand(
            "SELECT `id`, `ruleset`, `rule_key`, `sort_order`, `rule_text`, `enabled` FROM `capability_rules` " +
            "ORDER BY `ruleset`, `sort_order`, `id`"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var ruleset = reader.GetString(1);
                if (!rules.TryGetValue(ruleset, out var list))
                {
                    rules[ruleset] = list = [];
                }

                list.Add(new CapabilityRuleView(
                    reader.GetInt64(0), reader.GetString(2), Convert.ToInt32(reader.GetValue(3)), reader.GetString(4),
                    Convert.ToInt64(reader.GetValue(5)) != 0));
            }
        }

        var result = new List<CapabilityRulesetView>();
        using (var command = connectionFactory.CreateCommand(
            "SELECT `name`, `capability`, `description`, `enabled` FROM `capability_rulesets` " +
            "ORDER BY FIELD(`capability`, 'ScrumMaster', 'Planning', 'Builder', 'Review', 'Merge', 'Jira'), `name`"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var name = reader.GetString(0);
                result.Add(new CapabilityRulesetView(
                    name, reader.GetString(1), reader.GetString(2), Convert.ToInt64(reader.GetValue(3)) != 0,
                    rules.GetValueOrDefault(name) ?? []));
            }
        }

        return result;
    }

    public bool SetRulesetEnabled(string name, bool enabled)
    {
        if (!RulesetExists(name))
        {
            return false;
        }

        using var command = connectionFactory.CreateCommand(
            "UPDATE `capability_rulesets` SET `enabled` = @enabled WHERE `name` = @name");
        command.AddParameter("@enabled", ToDbBool(enabled));
        command.AddParameter("@name", name);
        command.ExecuteNonQuery();
        return true;
    }

    public RuleWriteResult Create(string ruleset, CapabilityRuleInput rule)
    {
        try
        {
            return WriteRule(ruleset, null, rule, (connection, transaction) =>
            {
                using var command = Command(connection, transaction,
                    "INSERT INTO `capability_rules` (`ruleset`, `rule_key`, `sort_order`, `rule_text`, `enabled`) " +
                    "VALUES (@ruleset, @key, @order, @text, @enabled)",
                    ("@ruleset", ruleset), ("@key", rule.RuleKey), ("@order", rule.SortOrder),
                    ("@text", rule.RuleText), ("@enabled", ToDbBool(rule.Enabled)));
                command.ExecuteNonQuery();
                var id = Scalar(connection, transaction, "SELECT LAST_INSERT_ID()");
                if (id <= 0) throw new InvalidOperationException("The inserted rule has no valid ID.");
                return id;
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(RuleWriteStatus.Duplicate);
        }
    }

    public RuleWriteResult Update(long id, CapabilityRuleInput rule)
    {
        using var lookup = connectionFactory.CreateCommand("SELECT `ruleset` FROM `capability_rules` WHERE `id` = @id");
        lookup.AddParameter("@id", id);
        if (lookup.ExecuteScalar() is not string ruleset)
        {
            return new(RuleWriteStatus.NotFound);
        }

        try
        {
            return WriteRule(ruleset, id, rule, (connection, transaction) =>
            {
                using var command = Command(connection, transaction,
                    "UPDATE `capability_rules` SET `rule_key` = @key, `sort_order` = @order, `rule_text` = @text, " +
                    "`enabled` = @enabled WHERE `id` = @id",
                    ("@key", rule.RuleKey), ("@order", rule.SortOrder), ("@text", rule.RuleText),
                    ("@enabled", ToDbBool(rule.Enabled)), ("@id", id));
                command.ExecuteNonQuery();
                return id;
            });
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(RuleWriteStatus.Duplicate);
        }
    }

    private RuleWriteResult WriteRule(string ruleset, long? replacingId, CapabilityRuleInput rule,
        Func<System.Data.IDbConnection, System.Data.IDbTransaction, long> write)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != System.Data.ConnectionState.Open) connection.Open();
        using var transaction = connection.BeginTransaction();
        using (var locked = Command(connection, transaction,
            "SELECT `name` FROM `capability_rulesets` WHERE `name` = @name FOR UPDATE", ("@name", ruleset)))
        {
            if (locked.ExecuteScalar() is not string) return new(RuleWriteStatus.NotFound);
        }

        var size = CapabilityRuleBudget.PromptBytes(rule.RuleText);
        var found = replacingId is null;
        using (var select = Command(connection, transaction,
            "SELECT `id`, `rule_text` FROM `capability_rules` WHERE `ruleset` = @name FOR UPDATE", ("@name", ruleset)))
        using (var reader = select.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetInt64(0) == replacingId) found = true;
                else size += CapabilityRuleBudget.PromptBytes(reader.GetString(1));
            }
        }

        if (!found) return new(RuleWriteStatus.NotFound);
        if (size > CapabilityRuleBudget.MaxPromptBytes) return new(RuleWriteStatus.BudgetExceeded);
        var id = write(connection, transaction);
        transaction.Commit();
        return new(RuleWriteStatus.Ok, View(id, rule));
    }

    public bool SetRuleEnabled(long id, bool enabled)
    {
        if (!RuleExists(id))
        {
            return false;
        }

        using var command = connectionFactory.CreateCommand(
            "UPDATE `capability_rules` SET `enabled` = @enabled WHERE `id` = @id");
        command.AddParameter("@enabled", ToDbBool(enabled));
        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
        return true;
    }

    public bool Delete(long id)
    {
        using var command = connectionFactory.CreateCommand("DELETE FROM `capability_rules` WHERE `id` = @id");
        command.AddParameter("@id", id);
        return command.ExecuteNonQuery() > 0;
    }

    public RuleReorderResult Reorder(string ruleset, IReadOnlyList<long> ruleIds)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        try
        {
            if (Scalar(connection, transaction,
                    "SELECT COUNT(*) FROM `capability_rulesets` WHERE `name` = @name", ("@name", ruleset)) == 0)
            {
                transaction.Rollback();
                return new(RuleWriteStatus.NotFound);
            }

            // Lock the ruleset's rows so a concurrent add or delete cannot slip between the check and the update.
            var current = new List<(long Id, string Key, string Text, bool Enabled)>();
            using (var select = Command(connection, transaction,
                "SELECT `id`, `rule_key`, `rule_text`, `enabled` FROM `capability_rules` WHERE `ruleset` = @name FOR UPDATE",
                ("@name", ruleset)))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    current.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                        Convert.ToInt64(reader.GetValue(3)) != 0));
                }
            }

            if (current.Count != ruleIds.Count || !current.Select(rule => rule.Id).ToHashSet().SetEquals(ruleIds))
            {
                transaction.Rollback();
                return new(RuleWriteStatus.Mismatch);
            }

            var byId = current.ToDictionary(rule => rule.Id);
            var result = new List<CapabilityRuleView>();
            for (var index = 0; index < ruleIds.Count; index++)
            {
                var order = (index + 1) * 10;
                using var update = Command(connection, transaction,
                    "UPDATE `capability_rules` SET `sort_order` = @order WHERE `id` = @id",
                    ("@order", order), ("@id", ruleIds[index]));
                update.ExecuteNonQuery();
                var rule = byId[ruleIds[index]];
                result.Add(new CapabilityRuleView(rule.Id, rule.Key, order, rule.Text, rule.Enabled));
            }

            transaction.Commit();
            return new(RuleWriteStatus.Ok, result);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static System.Data.IDbCommand Command(
        System.Data.IDbConnection connection, System.Data.IDbTransaction transaction, string sql,
        params (string Name, object Value)[] values)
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

    private static long Scalar(
        System.Data.IDbConnection connection, System.Data.IDbTransaction transaction, string sql,
        params (string Name, object Value)[] values)
    {
        using var command = Command(connection, transaction, sql, values);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private bool RulesetExists(string name)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT COUNT(*) FROM `capability_rulesets` WHERE `name` = @name");
        command.AddParameter("@name", name);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    // Checked first because MariaDB reports 0 affected rows for an UPDATE that changes nothing.
    private bool RuleExists(long id)
    {
        using var command = connectionFactory.CreateCommand("SELECT COUNT(*) FROM `capability_rules` WHERE `id` = @id");
        command.AddParameter("@id", id);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    // DFCommonLib's AddParameter(string, object) binds a bool as the VARCHAR 'True'/'False', which MariaDB rejects for the
    // BOOLEAN (TINYINT) columns in strict mode; always bind 1 or 0.
    internal static int ToDbBool(bool value) => value ? 1 : 0;

        private static CapabilityRuleView View(long id, CapabilityRuleInput rule) =>
        new(id, rule.RuleKey, rule.SortOrder, rule.RuleText, rule.Enabled);

    // MySQL error 1062 (duplicate entry); matched by message to avoid a provider dependency.
    private static bool IsDuplicate(DbException ex) =>
        ex.ErrorCode == 1062 || ex.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase);
}
