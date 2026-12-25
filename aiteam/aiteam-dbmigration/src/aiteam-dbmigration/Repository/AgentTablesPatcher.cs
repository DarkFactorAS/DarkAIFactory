using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Tables and seed data for the configurable aiAgent (Stage 1 and 2). Only adds new agent_* tables, one
/// settings constraint clause and seed rows; the old agents' tables are untouched.
/// Every patch is idempotent so it can recover from a failed history write.
/// </summary>
public static class AgentTablesPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "AgentTables";
        patcher.Init(system);

        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `agent_definitions` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `name` VARCHAR(255) NOT NULL,
                `role` TEXT NOT NULL,
                `behavior` TEXT NOT NULL,
                `llm_provider` ENUM('Claude', 'Copilot') NOT NULL DEFAULT 'Claude',
                `llm_model` VARCHAR(255) NULL,
                `enabled` BOOLEAN NOT NULL DEFAULT FALSE,
                `created_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated_at` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                `deleted_at` DATETIME NULL,
                PRIMARY KEY (`id`)
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_capabilities` (
                `agent_id` BIGINT NOT NULL,
                `capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NOT NULL,
                `enabled` BOOLEAN NOT NULL DEFAULT FALSE,
                PRIMARY KEY (`agent_id`, `capability`),
                CONSTRAINT `fk_agent_capabilities_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`) ON DELETE CASCADE
            )
            """,
            """
            BEGIN NOT ATOMIC
                IF EXISTS (
                    SELECT 1 FROM information_schema.`COLUMNS`
                    WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'manager_projects'
                        AND `COLUMN_NAME` = 'project_key') THEN
                    CREATE TABLE IF NOT EXISTS `agent_projects` (
                        `agent_id` BIGINT NOT NULL,
                        `project_key` VARCHAR(255) NOT NULL,
                        PRIMARY KEY (`agent_id`, `project_key`),
                        CONSTRAINT `fk_agent_projects_agent` FOREIGN KEY (`agent_id`)
                            REFERENCES `agent_definitions` (`id`) ON DELETE CASCADE,
                        CONSTRAINT `fk_agent_projects_manager_project` FOREIGN KEY (`project_key`)
                            REFERENCES `manager_projects` (`project_key`) ON DELETE CASCADE
                    );
                ELSE
                    CREATE TABLE IF NOT EXISTS `agent_projects` (
                        `agent_id` BIGINT NOT NULL,
                        `project_key` VARCHAR(255) NOT NULL,
                        PRIMARY KEY (`agent_id`, `project_key`),
                        CONSTRAINT `fk_agent_projects_agent` FOREIGN KEY (`agent_id`)
                            REFERENCES `agent_definitions` (`id`) ON DELETE CASCADE,
                        CONSTRAINT `fk_agent_projects_manager_project` FOREIGN KEY (`project_key`)
                            REFERENCES `manager_projects` (`jira_project_key`) ON DELETE CASCADE
                    );
                END IF;
            END
            """,
            // Same columns as manager_plans (including requirements_hash and source_updated) plus agent_id.
            """
            CREATE TABLE IF NOT EXISTS `agent_plans` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `agent_id` BIGINT NOT NULL,
                `manager_project_id` BIGINT NOT NULL,
                `jira_key` VARCHAR(255) NOT NULL,
                `plan` LONGTEXT NOT NULL,
                `posted_to_jira` BOOLEAN NOT NULL DEFAULT FALSE,
                `created` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `requirements_hash` CHAR(64) NULL,
                `source_updated` VARCHAR(64) NULL,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_agent_plans_agent_jira_key` (`agent_id`, `jira_key`),
                CONSTRAINT `fk_agent_plans_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`),
                CONSTRAINT `fk_agent_plans_project` FOREIGN KEY (`manager_project_id`)
                    REFERENCES `manager_projects` (`id`)
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_pull_requests` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `agent_id` BIGINT NOT NULL,
                `jira_key` VARCHAR(255) NOT NULL,
                `repository_url` VARCHAR(2048) NOT NULL,
                `pr_number` BIGINT NOT NULL,
                `pr_url` VARCHAR(700) NOT NULL,
                `created` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_agent_pull_requests_pr_url` (`pr_url`),
                KEY `ix_agent_pull_requests_jira_key` (`jira_key`),
                CONSTRAINT `fk_agent_pull_requests_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`)
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS `agent_review_attempts` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `agent_id` BIGINT NOT NULL,
                `pull_request_id` BIGINT NOT NULL,
                `github_comment_id` BIGINT NOT NULL,
                `attempts` INT NOT NULL DEFAULT 0,
                `status` VARCHAR(32) NOT NULL DEFAULT 'Pending',
                `created` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                `updated` DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                `last_error` TEXT NULL,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_agent_review_attempts_pr_comment` (`pull_request_id`, `github_comment_id`),
                CONSTRAINT `ck_agent_review_attempts_status` CHECK (
                    `status` IN ('Pending', 'InProgress', 'Resolved', 'Failed')),
                CONSTRAINT `fk_agent_review_attempts_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`),
                CONSTRAINT `fk_agent_review_attempts_pull_request` FOREIGN KEY (`pull_request_id`)
                    REFERENCES `agent_pull_requests` (`id`) ON DELETE CASCADE
            )
            """,
            // Default agent: provider Claude, disabled. Only inserted when no agent with that name exists.
            """
            INSERT INTO `agent_definitions` (`name`, `role`, `behavior`, `llm_provider`, `enabled`)
            SELECT 'aiAgent', 'Software development agent',
                'Plan, implement and review Jira issues in the configured projects.', 'Claude', FALSE
            FROM DUAL
            WHERE NOT EXISTS (SELECT 1 FROM `agent_definitions` WHERE `name` = 'aiAgent')
            """,
            // All capabilities off. Existing rows are never overwritten.
            """
            INSERT IGNORE INTO `agent_capabilities` (`agent_id`, `capability`, `enabled`)
            SELECT `agent`.`id`, `capability`.`name`, FALSE
            FROM (SELECT MIN(`id`) AS `id` FROM `agent_definitions` WHERE `name` = 'aiAgent') AS `agent`
            CROSS JOIN (
                SELECT 'Jira' AS `name` UNION ALL SELECT 'Planning'
                UNION ALL SELECT 'Builder' UNION ALL SELECT 'Review'
            ) AS `capability`
            WHERE `agent`.`id` IS NOT NULL
            """,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                    OR
                    (`client` = 'aiclaudeworker' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aiagent', 'GitHub.GitHubRepositoryToken', ''),
                ('aiagent', 'Claude.AnthropicApiKey', '')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """,
            // Stage 2: live status written by aiAgent. No ON DELETE CASCADE because agents are soft deleted.
            """
            CREATE TABLE IF NOT EXISTS `agent_status` (
                `agent_id` BIGINT NOT NULL,
                `state` ENUM('Idle', 'Running', 'Error', 'Disabled') NOT NULL DEFAULT 'Idle',
                `current_issue_key` VARCHAR(255) NULL,
                `current_capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NULL,
                `heartbeat_at` DATETIME NULL,
                PRIMARY KEY (`agent_id`),
                CONSTRAINT `fk_agent_status_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`)
            )
            """,
            // Dashboard: AI labels (comma-separated Jira label names) that mark an issue as handled by AI.
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'Claude.AnthropicApiKey', 'Claude.AgentModel', 'Dashboard.AiLabels'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                    OR
                    (`client` = 'aidashboard' AND `name` = 'Dashboard.AiLabels')
                    OR
                    (`client` = 'aiclaudeworker' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """,
            // Seeded from the existing workflow_labels rows so renamed labels survive an upgrade. The literal
            // list is only a fallback when no matching rows exist. An explicitly configured value is kept.
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aidashboard', 'Dashboard.AiLabels', COALESCE(
                    (SELECT GROUP_CONCAT(DISTINCT `label_name`
                            ORDER BY FIELD(`agent_name`, 'aimanager', 'aiworker', 'aiclaudeworker', 'aiagent'),
                                FIELD(`code_key`, 'PickupLabel', 'AnalyzedLabel', 'PlannedLabel')
                            SEPARATOR ',')
                        FROM `workflow_labels`
                        WHERE (`agent_name` = 'aimanager' AND `code_key` IN ('PickupLabel', 'AnalyzedLabel'))
                            OR (`agent_name` IN ('aiworker', 'aiclaudeworker') AND `code_key` = 'PickupLabel')
                            OR (`agent_name` = 'aiagent'
                                AND `code_key` IN ('PickupLabel', 'AnalyzedLabel', 'PlannedLabel'))),
                    'ai-manager-planned,ai-analyzed,ai-agent-picked,aiagent-picked,aiagent-analyzed,aiagent-planned'))
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """,
            // DFAI-194: docker container (aiagent-1..3) an agent belongs to. NULL = not assigned.
            """
            ALTER TABLE `agent_definitions`
                ADD COLUMN IF NOT EXISTS `container` VARCHAR(64) NULL
            """,
            // DFAI-209: Dashboard.ActiveStatuses (comma-separated Jira status names) for the AI tasks panel.
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'Claude.AnthropicApiKey', 'Claude.AgentModel', 'Dashboard.AiLabels',
                         'Dashboard.ActiveStatuses'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses'))
                    OR
                    (`client` = 'aiclaudeworker' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """,
            // DFAI-222: Dashboard.CardLabels (comma-separated Jira labels) shown as badges on the AI task cards.
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'Claude.AnthropicApiKey', 'Claude.AgentModel', 'Dashboard.AiLabels',
                         'Dashboard.ActiveStatuses', 'Dashboard.CardLabels'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels'))
                    OR
                    (`client` = 'aiclaudeworker' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """,
            // DFAI-226: one row per unit of work of a capability (usage capture). No cascade: agents are soft deleted.
            """
            CREATE TABLE IF NOT EXISTS `agent_runs` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `agent_id` BIGINT NOT NULL,
                `capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NOT NULL,
                `issue_key` VARCHAR(255) NULL,
                `provider` VARCHAR(32) NOT NULL,
                `model` VARCHAR(255) NULL,
                `started_at` DATETIME NOT NULL,
                `finished_at` DATETIME NULL,
                `llm_duration_ms` BIGINT NULL,
                `outcome` ENUM('Succeeded', 'Failed') NULL,
                `failure_reason` TEXT NULL,
                `input_tokens` BIGINT NULL,
                `output_tokens` BIGINT NULL,
                `cache_read_tokens` BIGINT NULL,
                `cache_write_tokens` BIGINT NULL,
                `cost_usd` DECIMAL(12,6) NULL,
                `tool_calls` INT NULL,
                `num_turns` INT NULL,
                PRIMARY KEY (`id`),
                KEY `ix_agent_runs_agent_started` (`agent_id`, `started_at`),
                CONSTRAINT `fk_agent_runs_agent` FOREIGN KEY (`agent_id`)
                    REFERENCES `agent_definitions` (`id`)
            )
            """,
            // DFAI-251: Dashboard.TeamName
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'Claude.AnthropicApiKey', 'Claude.AgentModel', 'Dashboard.AiLabels',
                         'Dashboard.ActiveStatuses', 'Dashboard.CardLabels', 'Dashboard.TeamName'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels',
                         'Dashboard.TeamName'))
                    OR
                    (`client` = 'aiclaudeworker' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """,
            // DFAI-268: last error per agent (kept apart from `state`, which the next Idle write overwrites).
            // All times UTC. Re-running is a no-op.
            """
            ALTER TABLE `agent_status`
                ADD COLUMN IF NOT EXISTS `last_error_at` DATETIME NULL,
                ADD COLUMN IF NOT EXISTS `last_error_capability` VARCHAR(32) NULL,
                ADD COLUMN IF NOT EXISTS `last_error_issue_key` VARCHAR(255) NULL,
                ADD COLUMN IF NOT EXISTS `last_error_message` VARCHAR(300) NULL
            """,
            // DFAI-269: lifecycle of a tracked pull request. Existing rows start as 'Open' and are corrected on their
            // next check; terminal rows are no longer polled on GitHub. No backfill runs here.
            """
            ALTER TABLE `agent_pull_requests`
                ADD COLUMN IF NOT EXISTS `state` ENUM('Open', 'Merged', 'Closed') NOT NULL DEFAULT 'Open',
                ADD COLUMN IF NOT EXISTS `state_updated` DATETIME NULL,
                ADD INDEX IF NOT EXISTS `ix_agent_pull_requests_state` (`state`)
            """,
            // DFAI-272: sticky marker that the issue needed human approval or clarification. Existing rows become
            // gated (fail closed: they are never merged automatically); aiagent inserts new rows with an explicit 0.
            """
            ALTER TABLE `agent_plans`
                ADD COLUMN IF NOT EXISTS `human_gated` TINYINT(1) NOT NULL DEFAULT 1,
                ADD COLUMN IF NOT EXISTS `human_gated_reason` VARCHAR(32) NULL
            """,
            // Usage panel: the quota utilization each provider last reported per window (aiagent writes it), and the
            // weighted-token budget the dashboard calibrates from it. All times UTC.
            """
            CREATE TABLE IF NOT EXISTS `llm_rate_limits` (
                `provider` VARCHAR(32) NOT NULL,
                `window_name` VARCHAR(32) NOT NULL,
                `utilization` DOUBLE NOT NULL,
                `resets_at` DATETIME NULL,
                `measured_at` DATETIME NOT NULL,
                `budget` DOUBLE NULL,
                `calibrated_at` DATETIME NULL,
                PRIMARY KEY (`provider`, `window_name`)
            )
            """,
            // Why a ready pull request was not merged automatically (null when nothing blocks it or it is not ready);
            // aiagent writes it each review cycle and the dashboard shows it next to the Merge button.
            """
            ALTER TABLE `agent_pull_requests`
                ADD COLUMN IF NOT EXISTS `auto_merge_blocked` VARCHAR(300) NULL
            """,
            // DFAI-467: seconds between polls per agent. Existing rows and new rows get 30; the CHECK keeps it in 5..86400.
            // Re-running safely replaces the constraint if the history write failed.
            """
            ALTER TABLE `agent_definitions`
                ADD COLUMN IF NOT EXISTS `poll_interval_seconds` INT NOT NULL DEFAULT 30,
                DROP CONSTRAINT IF EXISTS `ck_agent_definitions_poll_interval`,
                ADD CONSTRAINT `ck_agent_definitions_poll_interval`
                    CHECK (`poll_interval_seconds` BETWEEN 5 AND 86400)
            """,
            // DFAI-506: manual display order of agents. NULL = not ordered (sorted after ordered agents by name, id).
            """
            ALTER TABLE `agent_definitions`
                ADD COLUMN IF NOT EXISTS `sort_order` INT NULL
            """,
            // Backfill from the current name, id order as 0, 1, 2, ... so existing agents keep their visible order.
            // Only rows without a value are set, so re-running never overwrites a manual order. Empty table: no-op.
            """
            UPDATE `agent_definitions` AS `a`
            JOIN (
                SELECT `id`, ROW_NUMBER() OVER (ORDER BY `name`, `id`) - 1 AS `rn`
                FROM `agent_definitions`
            ) AS `r` ON `r`.`id` = `a`.`id`
            SET `a`.`sort_order` = `r`.`rn`
            WHERE `a`.`sort_order` IS NULL
            """,
            // DFAI-611: shutdown requests. The application always writes the timestamps with the database clock (NOW(6)),
            // never with a container clock.
            """
            CREATE TABLE IF NOT EXISTS `system_shutdown` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `requested_at` DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                `requested_by` VARCHAR(255) NULL,
                `state` ENUM('requested', 'restarted') NOT NULL DEFAULT 'requested',
                `restarted_at` DATETIME(6) NULL,
                PRIMARY KEY (`id`),
                KEY `ix_system_shutdown_state` (`state`)
            )
            """,
            // DFAI-611: running aiagent instances. Timestamps are written with the database clock (NOW(6)),
            // never with a container clock.
            """
            CREATE TABLE IF NOT EXISTS `agent_instances` (
                `instance` VARCHAR(255) NOT NULL,
                `started_at` DATETIME(6) NOT NULL,
                `heartbeat_at` DATETIME(6) NOT NULL,
                `state` ENUM('Running', 'ShuttingDown', 'Stopped') NOT NULL DEFAULT 'Running',
                PRIMARY KEY (`instance`)
            )
            """,
            // DFAI-671: persistent system pause (dashboard Shutdown). Timestamps are always written with the database
            // clock (NOW(6)), never with a container clock. An active pause is the row with the highest id where
            // `resumed_at IS NULL`. Stored separately from `system_shutdown`, which stays unchanged.
            """
            CREATE TABLE IF NOT EXISTS `system_pause` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `paused_at` DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
                `paused_by` VARCHAR(255) NULL,
                `resumed_at` DATETIME(6) NULL,
                `resumed_by` VARCHAR(255) NULL,
                PRIMARY KEY (`id`)
            )
            """,
            // DFAI-671: add the 'Paused' instance state. MODIFY is re-runnable and preserves existing rows.
            """
            ALTER TABLE `agent_instances` MODIFY `state` ENUM('Running', 'ShuttingDown', 'Stopped', 'Paused') NOT NULL DEFAULT 'Running'
            """,
            // DFAI-732: Claude "measure now" probe requests (dashboard writes, aiagent claims). Times UTC.
            """
            CREATE TABLE IF NOT EXISTS `llm_probe_requests` (
              `id` BIGINT NOT NULL AUTO_INCREMENT,
              `provider` VARCHAR(32) NOT NULL,
              `requested_at` DATETIME(6) NOT NULL,
              `requested_by` VARCHAR(255) NULL,
              `claimed_by` VARCHAR(255) NULL,
              `claimed_at` DATETIME(6) NULL,
              `completed_at` DATETIME(6) NULL,
              `status` ENUM('pending','running','done','failed','busy') NOT NULL DEFAULT 'pending',
              `error` VARCHAR(300) NULL,
              PRIMARY KEY (`id`),
              KEY `ix_llm_probe_requests_status_requested` (`status`, `requested_at`)
            )
            """,
            // DFAI-742: merge commit of a merged pull request (written by the aiagent ScrumMaster backfill, read by the dashboard). NULL until known.
            """
            ALTER TABLE `agent_pull_requests`
                ADD COLUMN IF NOT EXISTS `merge_commit_sha` CHAR(40) NULL,
                ADD COLUMN IF NOT EXISTS `merge_base_ref` VARCHAR(255) NULL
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
