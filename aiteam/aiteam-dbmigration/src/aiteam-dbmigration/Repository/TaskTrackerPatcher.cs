using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Makes <c>agent_tasks</c> the system of record for tasks, so Jira becomes an optional mirror: the flow steps
/// (statuses) and flags (formerly Jira labels) are defined in the database, tasks get their own key, flags,
/// comments and "blocks" links, and the ScrumMaster capability is added. Every patch is idempotent so a failed
/// history write can be recovered by rerunning the migration.
/// </summary>
public static class TaskTrackerPatcher
{
    public const string System = "TaskTracker";

    /// <summary>A flow step seed. <c>JiraSetting</c> names the setting whose value becomes the mirrored Jira status.</summary>
    public sealed record SeedStep(
        string Key, string Name, int SortOrder, string Category, bool IsInitial, string? JiraSetting, string JiraDefault,
        string? AutoAdvanceTo, string? AutoAdvanceWhen, string Description);

    public sealed record SeedFlag(string Key, string Name, string Description);

    public static readonly SeedStep[] Steps =
    [
        new("Backlog", "Backlog", 10, "ToDo", false, null, "Backlog", "Selected", "BlockersDone",
            "Not planned yet. The ScrumMaster moves a task with blockers to Selected for Development once every blocker is done."),
        new("ToDo", "To Do", 20, "ToDo", false, null, "To Do", "Selected", "BlockersDone",
            "Waiting. The ScrumMaster moves a task with blockers to Selected for Development once every blocker is done."),
        new("Selected", "Selected for Development", 30, "ToDo", true, "Jira.JiraStatusName", "Selected for Development",
            null, null, "Ready for the agents: Planning plans it and the Builder implements it once it is analyzed."),
        new("InProgress", "In Progress", 40, "InProgress", false, "Jira.JiraInProgressStatus", "In Progress", null, null,
            "The Builder is implementing the task."),
        new("CodeReview", "Code Review", 50, "InProgress", false, "Jira.JiraAnalysisOnlyStatus", "Code Review", null, null,
            "Analysis-only result posted by Planning; waits for a human."),
        new("InReview", "In Review", 60, "InProgress", false, "Jira.JiraInReviewStatus", "In Review", "Done", "PullRequestsMerged",
            "A pull request is open. The ScrumMaster moves the task to Done once every pull request is merged."),
        new("Done", "Done", 70, "Done", false, "Jira.JiraDoneStatus", "Done", null, null, "Finished.")
    ];

    public static readonly SeedFlag[] Flags =
    [
        new("aiagent-picked", "Picked up", "The Builder picked the task up; it is not picked up again."),
        new("aiagent-failed", "Failed", "Processing failed; the task is skipped until the flag is removed."),
        new("aiagent-ignored", "Ignored", "Set by a human to make the agents skip the task."),
        new("aiagent-analyzed", "Analyzed", "Planning posted the plan; the Builder only takes tasks with this flag."),
        new("aiagent-planned", "Planned", "Planning planned the task."),
        new("aiagent-needs-clarification", "Needs clarification", "Planning posted questions; remove the flag once they are answered."),
        new("aiagent-awaiting-approval", "Awaiting approval", "The plan needs human approval."),
        new("aiagent-approved", "Approved", "A human approved the plan."),
        new("aiagent-merge-requested", "Merge requested", "A human requested the merge of the ready pull request."),
        new("aiagent-ready-to-merge", "Ready to merge", "The pull request has no unresolved review threads."),
        new("aiagent-needs-closer-look", "Needs a closer look", "The reviewer asked for a closer human look."),
        new("aiagent-pr-tracking-pending", "PR tracking pending", "A pull request was opened but not yet recorded; the ScrumMaster recovers it."),
        new("aiagent-wontfix", "Won't fix", "Closed from the dashboard as won't fix.")
    ];

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);
        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `task_flow_steps` (
                `step_key` VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                `name` VARCHAR(255) NOT NULL,
                `description` VARCHAR(1000) NOT NULL DEFAULT '',
                `sort_order` INT NOT NULL DEFAULT 0,
                `category` ENUM('ToDo', 'InProgress', 'Done') NOT NULL DEFAULT 'ToDo',
                `is_initial` BOOLEAN NOT NULL DEFAULT FALSE,
                `is_system` BOOLEAN NOT NULL DEFAULT FALSE,
                `jira_status` VARCHAR(255) NULL,
                `auto_advance_to` VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL,
                `auto_advance_when` ENUM('BlockersDone', 'PullRequestsMerged') NULL,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                PRIMARY KEY (`step_key`)
            )
            """,
            "INSERT IGNORE INTO `task_flow_steps` (`step_key`, `name`, `description`, `sort_order`, `category`, " +
                "`is_initial`, `is_system`, `jira_status`, `auto_advance_to`, `auto_advance_when`) VALUES\n" +
                string.Join(",\n", Steps.Select(step =>
                    $"    ({Quote(step.Key)}, {Quote(step.Name)}, {Quote(step.Description)}, {step.SortOrder}, " +
                    $"{Quote(step.Category)}, {(step.IsInitial ? "TRUE" : "FALSE")}, TRUE, {JiraStatus(step)}, " +
                    $"{QuoteOrNull(step.AutoAdvanceTo)}, {QuoteOrNull(step.AutoAdvanceWhen)})")),
            """
            CREATE TABLE IF NOT EXISTS `task_flags` (
                `flag_key` VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                `name` VARCHAR(255) NOT NULL,
                `description` VARCHAR(1000) NOT NULL DEFAULT '',
                `is_system` BOOLEAN NOT NULL DEFAULT FALSE,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`flag_key`)
            )
            """,
            "INSERT IGNORE INTO `task_flags` (`flag_key`, `name`, `description`, `is_system`) VALUES\n" +
                string.Join(",\n", Flags.Select(flag =>
                    $"    ({Quote(flag.Key)}, {Quote(flag.Name)}, {Quote(flag.Description)}, TRUE)")),
            // Workflow labels renamed in the database stay valid flags.
            """
            INSERT IGNORE INTO `task_flags` (`flag_key`, `name`, `description`, `is_system`)
            SELECT LEFT(`label_name`, 64), `label_name`, `description`, TRUE
            FROM `workflow_labels`
            WHERE `agent_name` = 'aiagent' AND `label_name` REGEXP '^[A-Za-z0-9_.-]+$'
            """,
            """
            ALTER TABLE `agent_tasks`
                ADD COLUMN IF NOT EXISTS `task_key` VARCHAR(255) NULL AFTER `id`,
                ADD COLUMN IF NOT EXISTS `flow_step` VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL AFTER `status`,
                ADD COLUMN IF NOT EXISTS `issue_type` ENUM('Task', 'Sub-task', 'Epic') NOT NULL DEFAULT 'Task' AFTER `flow_step`,
                ADD COLUMN IF NOT EXISTS `parent_task_id` BIGINT NULL AFTER `issue_type`,
                ADD COLUMN IF NOT EXISTS `priority` INT NOT NULL DEFAULT 0 AFTER `parent_task_id`,
                ADD COLUMN IF NOT EXISTS `correlation_id` VARCHAR(64) NULL AFTER `priority`,
                ADD COLUMN IF NOT EXISTS `jira_synced_hash` CHAR(64) NULL AFTER `jira_key`,
                MODIFY COLUMN `title` VARCHAR(255) NOT NULL,
                MODIFY COLUMN `description` MEDIUMTEXT NOT NULL
            """,
            "ALTER TABLE `agent_tasks` DROP CONSTRAINT IF EXISTS `ck_agent_tasks_status`",
            """
            ALTER TABLE `agent_tasks`
                ADD UNIQUE KEY IF NOT EXISTS `uq_agent_tasks_task_key` (`task_key`),
                ADD KEY IF NOT EXISTS `ix_agent_tasks_project_step` (`project_key`, `flow_step`),
                ADD KEY IF NOT EXISTS `ix_agent_tasks_parent` (`parent_task_id`),
                ADD KEY IF NOT EXISTS `ix_agent_tasks_correlation` (`project_key`, `correlation_id`)
            """,
            """
            CREATE TABLE IF NOT EXISTS `task_key_counters` (
                `project_key` VARCHAR(64) NOT NULL,
                `last_number` BIGINT NOT NULL,
                PRIMARY KEY (`project_key`)
            )
            """,
            // New task keys continue after every key the system has seen, so they never reuse a key that existing
            // plans, pull requests or runs refer to.
            """
            INSERT INTO `task_key_counters` (`project_key`, `last_number`)
            SELECT `known`.`project_key`, MAX(`known`.`number`)
            FROM (
                SELECT UPPER(SUBSTRING(`k`, 1, LENGTH(`k`) - LENGTH(SUBSTRING_INDEX(`k`, '-', -1)) - 1)) AS `project_key`,
                    CAST(SUBSTRING_INDEX(`k`, '-', -1) AS UNSIGNED) AS `number`
                FROM (
                    SELECT `jira_key` AS `k` FROM `agent_tasks` WHERE `jira_key` IS NOT NULL
                    UNION ALL SELECT `jira_key` FROM `agent_plans`
                    UNION ALL SELECT `jira_key` FROM `agent_pull_requests`
                    UNION ALL SELECT `issue_key` FROM `agent_runs` WHERE `issue_key` IS NOT NULL
                ) AS `keys`
                WHERE `k` REGEXP '^[A-Za-z][A-Za-z0-9_]*-[0-9]+$'
            ) AS `known`
            GROUP BY `known`.`project_key`
            ON DUPLICATE KEY UPDATE `last_number` = GREATEST(`task_key_counters`.`last_number`, VALUES(`last_number`))
            """,
            // Existing rows keep their Jira key as task key. Rows that never reached Jira get a new key.
            "UPDATE `agent_tasks` SET `task_key` = UPPER(`jira_key`) WHERE `task_key` IS NULL AND `jira_key` IS NOT NULL " +
                "AND `jira_key` REGEXP '^[A-Za-z][A-Za-z0-9_]*-[0-9]+$'",
            """
            UPDATE `agent_tasks` AS `task`
            JOIN (
                SELECT `t`.`id`, UPPER(`t`.`project_key`) AS `project_key`,
                    COALESCE(`c`.`last_number`, 0) + ROW_NUMBER() OVER (PARTITION BY UPPER(`t`.`project_key`) ORDER BY `t`.`id`) AS `number`
                FROM `agent_tasks` AS `t`
                LEFT JOIN `task_key_counters` AS `c` ON `c`.`project_key` = UPPER(`t`.`project_key`)
                WHERE `t`.`task_key` IS NULL
            ) AS `numbered` ON `numbered`.`id` = `task`.`id`
            SET `task`.`task_key` = CONCAT(`numbered`.`project_key`, '-', `numbered`.`number`)
            """,
            """
            INSERT INTO `task_key_counters` (`project_key`, `last_number`)
            SELECT UPPER(`project_key`), MAX(CAST(SUBSTRING_INDEX(`task_key`, '-', -1) AS UNSIGNED))
            FROM `agent_tasks`
            WHERE `task_key` REGEXP '^[A-Za-z][A-Za-z0-9_]*-[0-9]+$'
            GROUP BY UPPER(`project_key`)
            ON DUPLICATE KEY UPDATE `last_number` = GREATEST(`task_key_counters`.`last_number`, VALUES(`last_number`))
            """,
            // Flow step of existing rows: their Jira status is not known here, so it is derived from the pull
            // requests (all merged: Done, any open: In Review). Issues already in Jira without a pull request go to
            // Backlog so nothing is planned twice; a human moves them on. Rows that never reached Jira start fresh.
            """
            UPDATE `agent_tasks` AS `task`
            SET `task`.`flow_step` = CASE
                WHEN EXISTS (SELECT 1 FROM `agent_pull_requests` AS `pr` WHERE `pr`.`jira_key` = `task`.`task_key`)
                    AND NOT EXISTS (SELECT 1 FROM `agent_pull_requests` AS `pr`
                        WHERE `pr`.`jira_key` = `task`.`task_key` AND `pr`.`state` <> 'Merged') THEN 'Done'
                WHEN EXISTS (SELECT 1 FROM `agent_pull_requests` AS `pr`
                    WHERE `pr`.`jira_key` = `task`.`task_key` AND `pr`.`state` = 'Open') THEN 'InReview'
                WHEN `task`.`jira_key` IS NOT NULL THEN 'Backlog'
                ELSE 'Selected'
            END
            WHERE `task`.`flow_step` IS NULL
            """,
            "UPDATE `agent_tasks` SET `status` = 'Created' WHERE `status` <> 'Created'",
            // Tasks already in Jira count as mirrored (same fingerprint as TaskMirrorHash, no flags yet), so the Jira
            // mirror leaves those issues alone until the task changes here.
            """
            UPDATE `agent_tasks` AS `task`
            JOIN `task_flow_steps` AS `step` ON `step`.`step_key` = `task`.`flow_step`
            SET `task`.`jira_synced_hash` = SHA2(CONCAT_WS(CHAR(31), `task`.`title`, `task`.`description`,
                COALESCE(`step`.`jira_status`, ''), ''), 256)
            WHERE `task`.`jira_key` IS NOT NULL AND `task`.`jira_synced_hash` IS NULL
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_task_flags` (
                `task_id` BIGINT NOT NULL,
                `flag_key` VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`task_id`, `flag_key`),
                KEY `ix_agent_task_flags_flag` (`flag_key`),
                CONSTRAINT `fk_agent_task_flags_task` FOREIGN KEY (`task_id`)
                    REFERENCES `agent_tasks` (`id`) ON DELETE CASCADE
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_task_comments` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `task_id` BIGINT NOT NULL,
                `author` VARCHAR(255) NOT NULL,
                `body` MEDIUMTEXT NOT NULL,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `jira_synced` BOOLEAN NOT NULL DEFAULT FALSE,
                PRIMARY KEY (`id`),
                KEY `ix_agent_task_comments_task` (`task_id`, `id`),
                CONSTRAINT `fk_agent_task_comments_task` FOREIGN KEY (`task_id`)
                    REFERENCES `agent_tasks` (`id`) ON DELETE CASCADE
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_task_links` (
                `blocker_task_id` BIGINT NOT NULL,
                `blocked_task_id` BIGINT NOT NULL,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`blocker_task_id`, `blocked_task_id`),
                KEY `ix_agent_task_links_blocked` (`blocked_task_id`),
                CONSTRAINT `fk_agent_task_links_blocker` FOREIGN KEY (`blocker_task_id`)
                    REFERENCES `agent_tasks` (`id`) ON DELETE CASCADE,
                CONSTRAINT `fk_agent_task_links_blocked` FOREIGN KEY (`blocked_task_id`)
                    REFERENCES `agent_tasks` (`id`) ON DELETE CASCADE
            )
            """,
            // ScrumMaster: moves tasks between flow steps (formerly part of the Jira capability).
            """
            ALTER TABLE `agent_capabilities`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster') NOT NULL
            """,
            """
            ALTER TABLE `agent_status`
                MODIFY COLUMN `current_capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster') NULL
            """,
            """
            ALTER TABLE `agent_runs`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster') NOT NULL
            """,
            """
            ALTER TABLE `capability_rulesets`
                MODIFY COLUMN `capability` ENUM('Jira', 'Planning', 'Builder', 'Review', 'ScrumMaster') NOT NULL
            """,
            // Agents that ran the Jira capability keep moving tasks: they get ScrumMaster with the same enabled state.
            """
            INSERT IGNORE INTO `agent_capabilities` (`agent_id`, `capability`, `enabled`)
            SELECT `agent_id`, 'ScrumMaster', `enabled` FROM `agent_capabilities` WHERE `capability` = 'Jira'
            """,
            // Conversation: who wrote a comment (agent, person, system note) and which comment it answers.
            """
            ALTER TABLE `agent_task_comments`
                ADD COLUMN IF NOT EXISTS `author_type` ENUM('Agent', 'User', 'System') NOT NULL DEFAULT 'Agent' AFTER `author`,
                ADD COLUMN IF NOT EXISTS `reply_to_id` BIGINT NULL AFTER `body`,
                ADD FOREIGN KEY IF NOT EXISTS `fk_agent_task_comments_reply` (`reply_to_id`)
                    REFERENCES `agent_task_comments` (`id`) ON DELETE SET NULL
            """,
            // Notes the dashboard wrote itself before the column existed.
            "UPDATE `agent_task_comments` SET `author_type` = 'System' WHERE `author` = 'AI Dashboard'",
            // Legacy Jira-backed tasks must import their Jira labels before any local capability can process them.
            """
            ALTER TABLE `agent_tasks`
                ADD COLUMN IF NOT EXISTS `jira_labels_synced` BOOLEAN NOT NULL DEFAULT TRUE AFTER `jira_synced_hash`;
            UPDATE `agent_tasks` SET `jira_labels_synced` = FALSE WHERE `jira_key` IS NOT NULL
            """,
            """
            ALTER TABLE `agent_task_flags`
                ADD COLUMN IF NOT EXISTS `blocker_managed` BOOLEAN NOT NULL DEFAULT FALSE
            """,
            // When a task started waiting. Nullable without a default, so already-waiting tasks stay NULL and show no duration.
            """
            ALTER TABLE `agent_tasks`
                ADD COLUMN IF NOT EXISTS `waiting_since` DATETIME NULL
            """,
            // Where a blocker link came from: a person ('manual') or the task queue ('queue'). Existing rows are manual.
            """
            ALTER TABLE `agent_task_links`
                ADD COLUMN IF NOT EXISTS `origin` ENUM('manual','queue') NOT NULL DEFAULT 'manual'
            """
        ];

        for (var i = 0; i < patches.Length; i++)
        {
            patcher.Patch(System, i + 1, patches[i]);
            if (!patcher.Successful())
            {
                return false;
            }
        }

        return true;
    }

    private static string JiraStatus(SeedStep step) =>
        step.JiraSetting is null
            ? Quote(step.JiraDefault)
            : $"COALESCE((SELECT NULLIF(TRIM(`value`), '') FROM `settings` WHERE `client` = 'aiagent' AND `name` = {Quote(step.JiraSetting)}), " +
              $"(SELECT NULLIF(TRIM(`value`), '') FROM `settings` WHERE `client` = 'shared' AND `name` = {Quote(step.JiraSetting)}), " +
              $"{Quote(step.JiraDefault)})";

    private static string QuoteOrNull(string? value) => value is null ? "NULL" : Quote(value);

    private static string Quote(string value) => CapabilityRulesPatcher.Quote(value);
}
