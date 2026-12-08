using AiAgent.Core;
using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

/// <summary>
/// Reads the enabled prompt rules of enabled rulesets (<c>capability_rules</c> joined with
/// <c>capability_rulesets</c>), ordered by <c>sort_order</c> and then <c>id</c>. Created by dbmigration
/// <c>CapabilityRules</c>.
/// </summary>
public sealed class CapabilityRuleRepository(IDbConnectionFactory connectionFactory) : ICapabilityRuleRepository
{
    public CapabilityRules Load()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT r.`ruleset`, r.`rule_text` FROM `capability_rules` r " +
            "JOIN `capability_rulesets` s ON s.`name` = r.`ruleset` " +
            "WHERE r.`enabled` = TRUE AND s.`enabled` = TRUE " +
            "ORDER BY r.`ruleset`, r.`sort_order`, r.`id`");
        using var reader = command.ExecuteReader();
        var rules = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            var ruleset = reader.GetString(0);
            if (!rules.TryGetValue(ruleset, out var list))
            {
                rules[ruleset] = list = [];
            }

            list.Add(reader.GetString(1));
        }

        return new CapabilityRules(rules.ToDictionary(
            entry => entry.Key, entry => (IReadOnlyList<string>)entry.Value, StringComparer.OrdinalIgnoreCase));
    }
}
