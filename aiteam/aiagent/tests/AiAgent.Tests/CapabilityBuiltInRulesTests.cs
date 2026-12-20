using AiAgent.Capabilities.Merge;
using AiAgent.Capabilities.Builder;
using AiAgent.Capabilities.Planning;
using AiAgent.Capabilities.Review;
using AiAgent.Core;
using AiAgent.Providers;
using AiAgent.Runner;
using AiTeam.Rules;

namespace AiAgent.Tests;

/// <summary>
/// The dashboard shows <see cref="CapabilityBuiltInRules"/> as what stays in code. These tests keep that page honest:
/// every guardrail listed there must be sent word for word in the prompt the agent really builds (including the
/// runner's addition), and the groups must match the editable rulesets.
/// </summary>
public sealed class CapabilityBuiltInRulesTests
{
    private static string Prompt(string ruleset)
    {
        var (prompt, mode) = ruleset switch
        {
            CapabilityRulesets.PlanningTriage => (
                PlanningPrompts.BuildTriagePrompt(new JiraIssue("DFAI-2", "Title", "Description") { ParentKey = "DFAI-1" }),
                RunnerModes.Plan),
            CapabilityRulesets.BuilderImplement => (
                PromptBuilder.BuildImplementationPrompt(new BuilderIssue("DFAI-2", "Title", "Description"), "Plan"),
                RunnerModes.Implement),
            // The Review ruleset has two prompts: one review comment, or a red build.
            CapabilityRulesets.ReviewFixComments => (
                ReviewPromptBuilder.Build([new ReviewComment(1, 10, 5, "src/a.cs", 3, "Fix it", "reviewer", "sha")]) +
                CiFixPromptBuilder.Build(
                    [new CiFailedCheck(1, "build", "failure", CiFailureKind.Code, [], "", "error CS1002")], ["src/a.cs"]),
                RunnerModes.Review),
            CapabilityRulesets.MergeMergeConflict => (
                MergeConflictPromptBuilder.Build("DFAI-2", "main", "feature/x", ["a.cs"]),
                RunnerModes.Merge),
            _ => throw new ArgumentOutOfRangeException(nameof(ruleset), ruleset, "No prompt for this ruleset.")
        };
        return RunnerPolicy.ComposePrompt(new RunnerRequest(Mode: mode, Prompt: prompt));
    }

    public static TheoryData<string, string> Guardrails()
    {
        var data = new TheoryData<string, string>();
        foreach (var ruleset in CapabilityBuiltInRules.All)
        {
            foreach (var rule in ruleset.Rules.Where(rule => rule.Kind == BuiltInRuleKind.Guardrail))
            {
                data.Add(ruleset.Name, rule.Key);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Guardrails))]
    public void EveryListedGuardrailIsSentWordForWord(string ruleset, string key)
    {
        var rule = CapabilityBuiltInRules.All.Single(set => set.Name == ruleset).Rules.Single(rule => rule.Key == key);
        Assert.Contains(rule.Text, Prompt(ruleset));
    }

    [Fact]
    public void GroupsMatchTheEditableRulesets()
    {
        Assert.Equal(
            [CapabilityRulesets.PlanningTriage, CapabilityRulesets.BuilderImplement,
                CapabilityRulesets.ReviewFixComments, CapabilityRulesets.MergeMergeConflict],
            CapabilityBuiltInRules.All.Select(set => set.Name));
    }

    [Fact]
    public void KeysAreUniqueAndEveryRuleIsExplained()
    {
        Assert.All(CapabilityBuiltInRules.All, set =>
        {
            Assert.Equal(set.Rules.Count, set.Rules.Select(rule => rule.Key).Distinct().Count());
            Assert.All(set.Rules, rule =>
            {
                Assert.False(string.IsNullOrWhiteSpace(rule.Text));
                Assert.False(string.IsNullOrWhiteSpace(rule.Explanation));
            });
        });
    }
}
