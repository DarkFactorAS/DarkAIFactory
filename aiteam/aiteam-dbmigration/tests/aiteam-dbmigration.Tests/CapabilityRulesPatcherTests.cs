using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class CapabilityRulesPatcherTests
{
    [Fact]
    public void Patcher_CreatesRulesetAndRuleTables()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(CapabilityRulesPatcher.Run(patcher));

        Assert.Equal("CapabilityRules", patcher.System);
        Assert.Equal([1, 2, 3, 4], patcher.Numbers);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `capability_rulesets`", patcher.Sql[0]);
        Assert.Contains("`capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NOT NULL", patcher.Sql[0]);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `capability_rules`", patcher.Sql[1]);
        Assert.Contains("UNIQUE KEY `uq_capability_rules_ruleset_key` (`ruleset`, `rule_key`)", patcher.Sql[1]);
        Assert.Contains("REFERENCES `capability_rulesets` (`name`) ON DELETE CASCADE", patcher.Sql[1]);
    }

    [Fact]
    public void Patcher_SeedsOneRulesetPerPromptWithoutOverwriting()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(CapabilityRulesPatcher.Run(patcher));

        Assert.StartsWith("INSERT IGNORE INTO `capability_rulesets`", patcher.Sql[2]);
        Assert.Contains("('Review.FixComments', 'Review',", patcher.Sql[2]);
        Assert.Contains("('Review.MergeConflict', 'Review',", patcher.Sql[2]);
        Assert.Contains("('Planning.Triage', 'Planning',", patcher.Sql[2]);
        Assert.Contains("('Builder.Implement', 'Builder',", patcher.Sql[2]);
        Assert.StartsWith("INSERT IGNORE INTO `capability_rules`", patcher.Sql[3]);
        Assert.Contains("('Review.MergeConflict', 'keep-both-sides', 20, 'Keep the intent of both sides", patcher.Sql[3]);
        // Apostrophes are doubled so the literal stays one SQL string.
        Assert.Contains("the repository''s instructions require", patcher.Sql[3]);
    }

    [Fact]
    public void SeedRules_BelongToSeededRulesetsAndAreUnique()
    {
        var names = CapabilityRulesPatcher.Rulesets.Select(ruleset => ruleset.Name).ToHashSet();
        Assert.All(CapabilityRulesPatcher.Rules, rule => Assert.Contains(rule.Ruleset, names));
        Assert.Equal(
            CapabilityRulesPatcher.Rules.Length,
            CapabilityRulesPatcher.Rules.Select(rule => (rule.Ruleset, rule.Key)).Distinct().Count());
        Assert.All(CapabilityRulesPatcher.Rules, rule => Assert.InRange(rule.Key.Length, 1, 64));
        Assert.All(names, name => Assert.Contains(CapabilityRulesPatcher.Rules, rule => rule.Ruleset == name));
    }

    [Fact]
    public void SeedRules_KeepGuardrailsOutOfTheDatabase()
    {
        // Guardrails stay in aiagent's prompt builders so a database edit cannot weaken them.
        Assert.DoesNotContain(CapabilityRulesPatcher.Rules, rule =>
            rule.Text.Contains("git push", StringComparison.OrdinalIgnoreCase) ||
            rule.Text.Contains("Allowed files", StringComparison.Ordinal) ||
            rule.Text.Contains("Edit ONLY", StringComparison.Ordinal) ||
            rule.Text.Contains("untrusted", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SeedBuilderRules_DoNotRunTheRetiredAgentsTestProjects()
    {
        var text = string.Join("\n", CapabilityRulesPatcher.Rules
            .Where(rule => rule.Ruleset == "Builder.Implement").Select(rule => rule.Text));
        Assert.Contains("aiteam/aiagent/tests/AiAgent.Tests/AiAgent.Tests.csproj", text);
        Assert.DoesNotContain("CodingAgent.Tests.csproj", text);
        Assert.DoesNotContain("ManagerAgent.Tests.csproj", text);
        Assert.DoesNotContain("ALL test projects", text);
    }

    [Fact]
    public void Quote_EscapesQuotesAndBackslashes() =>
        Assert.Equal(@"'it''s a \\ path'", CapabilityRulesPatcher.Quote(@"it's a \ path"));

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Patcher_StopsAtFailingPatch(int failingPatch)
    {
        var patcher = new RecordingPatcher(failingPatch);
        Assert.False(CapabilityRulesPatcher.Run(patcher));
        Assert.Equal(failingPatch, patcher.Sql.Count);
    }

    private sealed class RecordingPatcher(int failingPatch) : IDBPatcher
    {
        private bool _successful = true;
        public string System { get; private set; } = "";
        public List<string> Sql { get; } = [];
        public List<int> Numbers { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;
        public bool Patch(string system, int patchId, string sql)
        {
            Sql.Add(sql);
            Numbers.Add(patchId);
            _successful = patchId != failingPatch;
            return _successful;
        }
        public bool Successful() => _successful;
    }
}
