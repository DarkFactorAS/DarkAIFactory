using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

public static class IntegrationSettingsPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "IntegrationSettings";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            CREATE TABLE IF NOT EXISTS `settings` (
                `client` VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                `name` VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
                `value` TEXT NOT NULL,
                PRIMARY KEY (`client`, `name`),
                CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aibuildpage') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                )
            )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 2,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('shared', 'Jira.JiraBaseUrl', ''),
                ('shared', 'Jira.JiraEmail', ''),
                ('shared', 'Jira.JiraApiToken', ''),
                ('shared', 'Jira.JiraProjectKey', 'DFAI'),
                ('shared', 'Jira.JiraStatusName', 'Selected for Development'),
                ('shared', 'Jira.JiraJql', ''),
                ('shared', 'Jira.JiraInProgressStatus', 'In Progress'),
                ('shared', 'Jira.JiraInReviewStatus', 'In Review'),
                ('shared', 'GitHub.AgentGitHubToken', ''),
                ('aimanager', 'GitHub.GitHubRepositoryToken', ''),
                ('aiworker', 'GitHub.GitHubRepositoryToken', ''),
                ('aibuildpage', 'GitHub.GitHubRepositoryToken', '')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 3,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('shared', 'Jira.JiraAssigneeAccountId', '')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 4,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aibuildpage') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 5,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aiworker', 'GitHub.AgentModel', 'gpt-5-mini')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        // Rename the aibuildpage client to aidashboard: widen the constraint, move the rows, then narrow it.
        patcher.Patch(system, 6,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aibuildpage', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 7,
            """
            UPDATE IGNORE `settings` SET `client` = 'aidashboard' WHERE `client` = 'aibuildpage'
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 8,
            """
            DELETE FROM `settings` WHERE `client` = 'aibuildpage'
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 9,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken'))
                    OR
                    (`client` IN ('aimanager', 'aiworker', 'aidashboard') AND `name` IN
                        ('Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel', 'GitHub.GitHubRepositoryToken',
                         'GitHub.AgentModel'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        // Add the aiclaudeworker client (Claude Code CLI worker) with its Claude credentials and model.
        patcher.Patch(system, 10,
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
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 11,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aiclaudeworker', 'GitHub.GitHubRepositoryToken', ''),
                ('aiclaudeworker', 'Claude.AnthropicApiKey', ''),
                ('aiclaudeworker', 'Claude.AgentModel', 'claude-sonnet-5-5')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 12,
            "DELETE FROM `settings` WHERE `client` = 'shared' AND `name` = 'Jira.JiraJql'");
        return patcher.Successful();
    }

    // DFAI-446: Dashboard.WaitingAlertMinutes (minutes before a waiting task raises an alert; default 60).
    // Runs after LegacyAgentCleanupPatcher, which owns the final ck_settings_scope constraint.
    public static bool RunWaitingAlertMinutes(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsWaitingAlert";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel',
                         'GitHub.AgentModel', 'Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel',
                         'Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels', 'Dashboard.TeamName',
                         'Dashboard.WaitingAlertMinutes'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels',
                         'Dashboard.TeamName', 'Dashboard.WaitingAlertMinutes'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 2,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aidashboard', 'Dashboard.WaitingAlertMinutes', '60')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        return patcher.Successful();
    }

    // DFAI-457: Dashboard.StatusOrder (comma-separated Jira status names; empty = default order).
    // Runs after RunWaitingAlertMinutes, which owns the previous ck_settings_scope constraint.
    public static bool RunStatusOrder(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsStatusOrder";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel',
                         'GitHub.AgentModel', 'Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel',
                         'Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels', 'Dashboard.TeamName',
                         'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels',
                         'Dashboard.TeamName', 'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """);
        return patcher.Successful();
    }

    // DFAI-535: Dashboard.StuckTaskMinutes (minutes before a running task is flagged as taking a long time; default 10).
    // Runs after RunStatusOrder, which owns the previous ck_settings_scope constraint.
    public static bool RunStuckTaskMinutes(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsStuckTask";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel',
                         'GitHub.AgentModel', 'Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel',
                         'Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels', 'Dashboard.TeamName',
                         'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder', 'Dashboard.StuckTaskMinutes'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels',
                         'Dashboard.TeamName', 'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder',
                         'Dashboard.StuckTaskMinutes'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 2,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aidashboard', 'Dashboard.StuckTaskMinutes', '10')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        return patcher.Successful();
    }

    // DFAI-685: GitHub.ReviewEnabled (global; 'false' = review never blocks merge; default 'true').
    public static bool RunReviewEnabled(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsReviewEnabled";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('shared', 'GitHub.ReviewEnabled', 'true')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        return patcher.Successful();
    }

    // DFAI-749: GitHub.CopilotReviewTimeoutMinutes (global; minutes a sub-task PR may wait in InReview without any Copilot review before it is merged anyway; 0 = off; default 15).
    public static bool RunCopilotReviewTimeout(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsCopilotReviewTimeout";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES ('shared', 'GitHub.CopilotReviewTimeoutMinutes', '15') ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        return patcher.Successful();
    }

    // DFAI-701: Dashboard.SpeechLanguage (BCP 47 Web Speech language for the mic; nb-NO or en-US; default nb-NO). Runs after RunStuckTaskMinutes, which owns the previous ck_settings_scope constraint.
    public static bool RunSpeechLanguage(IDBPatcher patcher)
    {
        const string system = "IntegrationSettingsSpeechLanguage";
        patcher.Init(system);
        patcher.Patch(system, 1,
            """
            ALTER TABLE `settings`
                DROP CONSTRAINT `ck_settings_scope`,
                ADD CONSTRAINT `ck_settings_scope` CHECK (
                    (`client` = 'shared' AND `name` NOT IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey', 'Claude.AgentModel',
                         'GitHub.AgentModel', 'Jira.JiraPickupLabel', 'Jira.JiraAnalyzedLabel',
                         'Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels', 'Dashboard.TeamName',
                         'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder', 'Dashboard.StuckTaskMinutes',
                         'Dashboard.SpeechLanguage'))
                    OR
                    (`client` = 'aidashboard' AND `name` IN
                        ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels',
                         'Dashboard.TeamName', 'Dashboard.WaitingAlertMinutes', 'Dashboard.StatusOrder',
                         'Dashboard.StuckTaskMinutes', 'Dashboard.SpeechLanguage'))
                    OR
                    (`client` = 'aiagent' AND `name` IN
                        ('GitHub.GitHubRepositoryToken', 'Claude.AnthropicApiKey'))
                )
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        patcher.Patch(system, 2,
            """
            INSERT INTO `settings` (`client`, `name`, `value`) VALUES
                ('aidashboard', 'Dashboard.SpeechLanguage', 'nb-NO')
            ON DUPLICATE KEY UPDATE `value` = `settings`.`value`
            """);
        return patcher.Successful();
    }
}
