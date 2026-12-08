using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Prompt rules of the aiAgent capabilities, moved out of the prompt builders so they can be changed without a
/// release. A capability with more than one kind of prompt has one ruleset per prompt (Review: <c>Review.FixComments</c>
/// and <c>Review.MergeConflict</c>). Only tunable rules are stored; the security guardrails stay in aiagent's code.
/// aiagent reloads the rules every agent cycle. Seeds are insert only: rules edited, disabled or deleted in the
/// database are kept. Every patch is idempotent so it can recover from a failed history write.
/// </summary>
public static class CapabilityRulesPatcher
{
    public sealed record SeedRuleset(string Name, string Capability, string Description);

    public sealed record SeedRule(string Ruleset, string Key, int SortOrder, string Text);

    public static readonly SeedRuleset[] Rulesets =
    [
        new("Planning.Triage", "Planning", "Rules for the Planning capability's triage prompt (runner plan mode)."),
        new("Builder.Implement", "Builder", "Rules for the Builder capability's implementation prompt (runner implement mode)."),
        new("Review.FixComments", "Review", "Rules for the Review capability's prompt that fixes pull request review comments (runner review mode)."),
        new("Review.MergeConflict", "Review", "Rules for the Review capability's prompt that resolves merge conflicts of a requested merge (runner merge mode).")
    ];

    // Text as it was hard-coded in the prompt builders before the move.
    public static readonly SeedRule[] Rules =
    [
        new("Builder.Implement", "repository-guidance", 10,
            "Follow the repository's AGENTS.md, CLAUDE.md, README.md, Copilot instructions, and relevant Markdown workflow/coding rules. Report the changes and any validation you can perform."),
        new("Builder.Implement", "run-tests", 20,
            "Shell execution is enabled because you run inside Docker. Before completing, run the unit tests that the repository's instructions require, and the test projects that cover the projects you changed, using `dotnet test <csproj>` (in DarkAIFactory: aiteam/aiagent/tests/AiAgent.Tests/AiAgent.Tests.csproj and, for database changes, aiteam/aiteam-dbmigration/tests/aiteam-dbmigration.Tests/aiteam-dbmigration.Tests.csproj). Do not run the test projects of the retired agents (aiteam/aiworker, aiteam/aiclaudeworker, aiteam/aimanager, aiteam/aijiramanager, aiteam/aireviewworker). If tests fail, determine whether the failure is a deliberate consequence of your changes (then update the tests) or something that broke unintentionally (then do not hide it; report it clearly in your task result for the Jira comment). Only report tests you actually ran."),
        new("Planning.Triage", "repository-guidance", 10,
            "First read the repository's root AGENTS.md, README.md, .github/copilot-instructions.md, and any relevant Markdown workflow or coding-guideline files."),
        new("Planning.Triage", "check-requirements", 20,
            "Check that the requirements and acceptance criteria are clear and consistent. Never guess: ask for clarification instead."),
        new("Planning.Triage", "clarify-only-when-critical", 30,
            "Ask for feedback (\"clarify\") only when it is critical: the requirement is ambiguous in a way that could make the work wrong or unsafe. Decide smaller matters yourself and list the assumptions you made in \"plan\"."),
        new("Planning.Triage", "split-needs-full-plan", 40,
            "When the work needs several sub-tasks or steps (\"split\"), \"plan\" is required and must be the full, detailed implementation plan for the whole task: it is written on the main task and a human approves it before any sub-task is created or implemented."),
        new("Planning.Triage", "self-contained-subtasks", 50,
            "Write every sub-task \"description\" in cleartext so that it is self-contained: what to do, the files involved and the acceptance criteria. Do not refer to information that exists only in your reasoning."),
        new("Planning.Triage", "subtask-branches", 60,
            "The main task gets a branch named after its task key like normal. Every sub-task branches off that main task branch and its pull request is merged into the main task branch, not the default branch. aiAgent adds these branch and pull request instructions to each sub-task automatically; do not contradict them."),
        new("Planning.Triage", "blocked-tasks", 70,
            "Tasks that are blocked by other open tasks may still be triaged and planned. They are only handed to the builder when every blocking task is Done."),
        new("Planning.Triage", "create-tasks-only-when-asked", 80,
            "Choose \"create_tasks\" only when the title or description explicitly asks for Jira tasks or issues to be created. Never choose it just because the work is large; use \"split\" for that. Each task becomes a separate top-level Jira task in the same project, so write every \"description\" in cleartext and self-contained, using the repository to make it concrete. Nothing is implemented for this task itself."),
        new("Review.FixComments", "smallest-change", 10,
            "Make the smallest change that addresses each comment."),
        new("Review.FixComments", "no-change-needed", 20,
            "If a comment needs no code change, leave the files untouched."),
        new("Review.MergeConflict", "resolve-all-markers", 10,
            "Resolve every conflict marker in the conflicted files and remove all markers."),
        new("Review.MergeConflict", "keep-both-sides", 20,
            "Keep the intent of both sides: combine the base branch changes and the head branch changes so that neither is lost."),
        new("Review.MergeConflict", "must-compile", 30,
            "The result must compile and keep existing tests passing."),
    ];

    public static bool Run(IDBPatcher patcher)
    {
        const string system = "CapabilityRules";
        patcher.Init(system);

        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `capability_rulesets` (
                `name` VARCHAR(64) NOT NULL,
                `capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NOT NULL,
                `description` VARCHAR(500) NOT NULL DEFAULT '',
                `enabled` BOOLEAN NOT NULL DEFAULT TRUE,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                PRIMARY KEY (`name`),
                KEY `ix_capability_rulesets_capability` (`capability`)
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `capability_rules` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `ruleset` VARCHAR(64) NOT NULL,
                `rule_key` VARCHAR(64) NOT NULL,
                `sort_order` INT NOT NULL DEFAULT 0,
                `rule_text` TEXT NOT NULL,
                `enabled` BOOLEAN NOT NULL DEFAULT TRUE,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_capability_rules_ruleset_key` (`ruleset`, `rule_key`),
                KEY `ix_capability_rules_ruleset_order` (`ruleset`, `sort_order`),
                CONSTRAINT `fk_capability_rules_ruleset` FOREIGN KEY (`ruleset`)
                    REFERENCES `capability_rulesets` (`name`) ON DELETE CASCADE ON UPDATE CASCADE
            )
            """,
            "INSERT IGNORE INTO `capability_rulesets` (`name`, `capability`, `description`) VALUES\n" +
                string.Join(",\n", Rulesets.Select(ruleset =>
                    $"    ({Quote(ruleset.Name)}, {Quote(ruleset.Capability)}, {Quote(ruleset.Description)})")),
            "INSERT IGNORE INTO `capability_rules` (`ruleset`, `rule_key`, `sort_order`, `rule_text`) VALUES\n" +
                string.Join(",\n", Rules.Select(rule =>
                    $"    ({Quote(rule.Ruleset)}, {Quote(rule.Key)}, {rule.SortOrder}, {Quote(rule.Text)})"))
        ];

        for (var i = 0; i < patches.Length; i++)
        {
            patcher.Patch(system, i + 1, patches[i]);
            if (!patcher.Successful())
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A MariaDB string literal: backslashes and single quotes are escaped.</summary>
    public static string Quote(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "''") + "'";
}
