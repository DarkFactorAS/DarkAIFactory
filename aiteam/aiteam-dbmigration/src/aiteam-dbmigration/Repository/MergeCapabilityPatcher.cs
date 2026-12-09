using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// The Merge capability: carries out the merge requested from the dashboard (formerly part of Review). Adds
/// <c>Merge</c> to the capability enums, moves the <c>Review.MergeConflict</c> ruleset to <c>Merge.MergeConflict</c>
/// (renamed in place, so the rules follow through ON UPDATE CASCADE and dashboard edits survive) and enables Merge
/// for every agent that has Review, with the same enabled state. It runs after <see cref="TaskTrackerPatcher"/>, which
/// last redefines the enums. Every patch is idempotent so it can recover from a failed history write.
/// </summary>
public static class MergeCapabilityPatcher
{
    public const string OldRuleset = "Review.MergeConflict";
    public const string NewRuleset = "Merge.MergeConflict";

    public static bool Run(IDBPatcher patcher)
    {
        const string system = "MergeCapability";
        patcher.Init(system);

        string[] patches =
        [
            """
            ALTER TABLE `agent_capabilities`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster', 'Merge') NOT NULL
            """,
            """
            ALTER TABLE `agent_status`
                MODIFY COLUMN `current_capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster', 'Merge') NULL
            """,
            """
            ALTER TABLE `agent_runs`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster', 'Merge') NOT NULL
            """,
            """
            ALTER TABLE `capability_rulesets`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster', 'Merge') NOT NULL
            """,
            // Rename in place; the foreign key from capability_rules cascades the new name to the rules.
            $"""
            UPDATE `capability_rulesets`
            SET `name` = '{NewRuleset}', `capability` = 'Merge',
                `description` = 'Rules for the Merge capability''s prompt that resolves merge conflicts of a requested merge (runner merge mode).'
            WHERE `name` = '{OldRuleset}'
              AND NOT EXISTS (SELECT 1 FROM (SELECT `name` FROM `capability_rulesets`) AS `existing` WHERE `existing`.`name` = '{NewRuleset}')
            """,
            // Agents that had Review keep their merge button working: they get Merge with the same enabled state.
            """
            INSERT IGNORE INTO `agent_capabilities` (`agent_id`, `capability`, `enabled`)
            SELECT `agent_id`, 'Merge', `enabled` FROM `agent_capabilities` WHERE `capability` = 'Review'
            """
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
}
