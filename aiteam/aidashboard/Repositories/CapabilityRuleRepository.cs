using System.Data.Common;
using DFCommonLib.DataAccess;

namespace AiDashboard.Rules;

public sealed record CapabilityRuleView(long Id, string RuleKey, int SortOrder, string RuleText, bool Enabled);

public sealed record CapabilityRulesetView(
    string Name, string Capability, string Description, bool Enabled, IReadOnlyList<CapabilityRuleView> Rules);

public sealed record CapabilityRuleInput(string RuleKey, int SortOrder, string RuleText, bool Enabled);

public enum RuleWriteStatus { Ok, NotFound, Duplicate }

public sealed record RuleWriteResult(RuleWriteStatus Status, CapabilityRuleView? Rule = null);

public interface ICapabilityRuleRepository
{
    IReadOnlyList<CapabilityRulesetView> List();
    bool SetRulesetEnabled(string name, bool enabled);
    RuleWriteResult Create(string ruleset, CapabilityRuleInput rule);
    RuleWriteResult Update(long id, CapabilityRuleInput rule);
    bool Delete(long id);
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
            "ORDER BY FIELD(`capability`, 'Jira', 'Planning', 'Builder', 'Review'), `name`"))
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
        command.AddParameter("@enabled", enabled);
        command.AddParameter("@name", name);
        command.ExecuteNonQuery();
        return true;
    }

    public RuleWriteResult Create(string ruleset, CapabilityRuleInput rule)
    {
        if (!RulesetExists(ruleset))
        {
            return new(RuleWriteStatus.NotFound);
        }

        try
        {
            using (var command = connectionFactory.CreateCommand(
                "INSERT INTO `capability_rules` (`ruleset`, `rule_key`, `sort_order`, `rule_text`, `enabled`) " +
                "VALUES (@ruleset, @key, @order, @text, @enabled)"))
            {
                command.AddParameter("@ruleset", ruleset);
                AddRule(command, rule);
                command.ExecuteNonQuery();
            }

            // (ruleset, rule_key) is unique, so the new row is found by its key without relying on LAST_INSERT_ID()
            // running on the same connection.
            using var select = connectionFactory.CreateCommand(
                "SELECT `id` FROM `capability_rules` WHERE `ruleset` = @ruleset AND `rule_key` = @key");
            select.AddParameter("@ruleset", ruleset);
            select.AddParameter("@key", rule.RuleKey);
            return new(RuleWriteStatus.Ok, View(Convert.ToInt64(select.ExecuteScalar()), rule));
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(RuleWriteStatus.Duplicate);
        }
    }

    public RuleWriteResult Update(long id, CapabilityRuleInput rule)
    {
        if (!RuleExists(id))
        {
            return new(RuleWriteStatus.NotFound);
        }

        try
        {
            using var command = connectionFactory.CreateCommand(
                "UPDATE `capability_rules` SET `rule_key` = @key, `sort_order` = @order, `rule_text` = @text, " +
                "`enabled` = @enabled WHERE `id` = @id");
            AddRule(command, rule);
            command.AddParameter("@id", id);
            command.ExecuteNonQuery();
            return new(RuleWriteStatus.Ok, View(id, rule));
        }
        catch (DbException ex) when (IsDuplicate(ex))
        {
            return new(RuleWriteStatus.Duplicate);
        }
    }

    public bool Delete(long id)
    {
        using var command = connectionFactory.CreateCommand("DELETE FROM `capability_rules` WHERE `id` = @id");
        command.AddParameter("@id", id);
        return command.ExecuteNonQuery() > 0;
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

    private static void AddRule(IBluDbCommand command, CapabilityRuleInput rule)
    {
        command.AddParameter("@key", rule.RuleKey);
        command.AddParameter("@order", rule.SortOrder);
        command.AddParameter("@text", rule.RuleText);
        command.AddParameter("@enabled", rule.Enabled);
    }

    private static CapabilityRuleView View(long id, CapabilityRuleInput rule) =>
        new(id, rule.RuleKey, rule.SortOrder, rule.RuleText, rule.Enabled);

    // MySQL error 1062 (duplicate entry); matched by message to avoid a provider dependency.
    private static bool IsDuplicate(DbException ex) =>
        ex.ErrorCode == 1062 || ex.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase);
}
