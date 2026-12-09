using System.Text;
using AiTeam.Rules;
using DFCommonLib.Logger;

namespace AiAgent.Core;

/// <summary>
/// Names of the rulesets in <c>capability_rulesets</c>. A capability that sends more than one kind of prompt has one
/// ruleset per prompt (Review: fixing review comments; Merge: resolving merge conflicts).
/// </summary>
public static class CapabilityRulesets
{
    public const string PlanningTriage = "Planning.Triage";
    public const string BuilderImplement = "Builder.Implement";
    public const string ReviewFixComments = "Review.FixComments";
    public const string MergeMergeConflict = "Merge.MergeConflict";
}

/// <summary>
/// The enabled prompt rules of every ruleset, loaded from the database once per agent cycle. Only the tunable rules
/// live in the database; the security guardrails (untrusted data, allowed files, no Git commands, no pushes) stay in
/// the prompt builders and are always sent, whatever the database holds.
/// </summary>
public sealed class CapabilityRules
{
    public static CapabilityRules Empty { get; } = new(new Dictionary<string, IReadOnlyList<string>>());

    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _rules;

    public CapabilityRules(IReadOnlyDictionary<string, IReadOnlyList<string>> rules)
    {
        _rules = new Dictionary<string, IReadOnlyList<string>>(rules, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The rules of one ruleset in order; empty when the ruleset has none or does not exist.</summary>
    public IReadOnlyList<string> For(string ruleset) =>
        _rules.TryGetValue(ruleset, out var rules) ? rules : [];

    /// <summary>
    /// Writes a "Rules:" list: the fixed guardrails first, then the configured rules. Blank rules are skipped and
    /// the continuation lines of a multi-line rule are indented so they stay part of its bullet. Writes nothing when
    /// both lists are empty.
    /// </summary>
    public static void AppendRules(StringBuilder prompt, IEnumerable<string> guardrails, IEnumerable<string>? configured)
    {
        var remaining = (long)CapabilityRuleBudget.MaxPromptBytes;
        var bounded = new List<string>();
        foreach (var rule in configured ?? [])
        {
            var size = CapabilityRuleBudget.PromptBytes(rule);
            if (size > remaining)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, "CapabilityRules",
                    "Configured rules exceed the prompt budget; remaining rules were omitted.");
                break;
            }
            remaining -= size;
            bounded.Add(rule);
        }
        var rules = guardrails.Concat(bounded).Select(rule => rule.Trim()).Where(rule => rule.Length > 0).ToList();
        if (rules.Count == 0)
        {
            return;
        }

        prompt.AppendLine("Rules:");
        foreach (var rule in rules)
        {
            var lines = rule.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            prompt.AppendLine($"- {lines[0].TrimEnd()}");
            foreach (var line in lines.Skip(1).Where(line => line.Trim().Length > 0))
            {
                prompt.AppendLine($"  {line.Trim()}");
            }
        }
    }
}

/// <summary>Reads the enabled rules of every ruleset from <c>capability_rules</c>.</summary>
public interface ICapabilityRuleRepository
{
    CapabilityRules Load();
}
