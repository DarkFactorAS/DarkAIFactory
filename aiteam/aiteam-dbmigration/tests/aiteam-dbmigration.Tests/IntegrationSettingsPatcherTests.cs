using dbmigration.Repository;
using DFCommonLib.DataAccess;
using System.Text.RegularExpressions;

namespace dbmigration.Tests;

public sealed class IntegrationSettingsPatcherTests
{
    private static readonly string[] Clients = ["aimanager", "aiworker", "aibuildpage"];

    [Fact]
    public void Patcher_SeedsExactlyTheRowsRequiredByEveryClient()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.Run(patcher));
        var insertSql = patcher.Sql.Where(sql => sql.StartsWith("INSERT INTO", StringComparison.Ordinal));
        var values = Regex.Matches(string.Join(Environment.NewLine, insertSql),
            @"\('([^']+)', '([^']+)', '([^']*)'\)")
            .ToDictionary(match => (Client: match.Groups[1].Value, Name: match.Groups[2].Value),
                match => match.Groups[3].Value);

        Assert.Equal(17, values.Count);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[4]);
        Assert.Contains("DROP CONSTRAINT `ck_settings_scope`", patcher.Sql[3]);
        Assert.Contains("'GitHub.AgentModel'", patcher.Sql[3]);
        Assert.Contains("('aiworker', 'GitHub.AgentModel', 'gpt-5-mini')", patcher.Sql[4]);
        Assert.Equal(10, values.Keys.Count(key => key.Client == "shared"));
        Assert.DoesNotContain("Label", string.Join(",", values.Keys.Select(key => key.Name)));
        Assert.Empty(values[("shared", "Jira.JiraAssigneeAccountId")]);
        Assert.Empty(values[("shared", "Jira.JiraApiToken")]);
        Assert.Empty(values[("shared", "GitHub.AgentGitHubToken")]);
        Assert.Equal("gpt-5-mini", values[("aiworker", "GitHub.AgentModel")]);
        Assert.Equal(3, values.Keys.Count(key => key.Client == "aiclaudeworker"));
        Assert.Empty(values[("aiclaudeworker", "GitHub.GitHubRepositoryToken")]);
        Assert.Empty(values[("aiclaudeworker", "Claude.AnthropicApiKey")]);
        Assert.Equal("claude-sonnet-5-5", values[("aiclaudeworker", "Claude.AgentModel")]);
        Assert.Contains("`client` = 'aiclaudeworker' AND `name` IN", patcher.Sql[9]);
        Assert.Contains("'Claude.AnthropicApiKey'", patcher.Sql[9]);
        foreach (var client in Clients)
        {
            Assert.Equal(client == "aiworker" ? 2 : 1, values.Keys.Count(key => key.Client == client));
            Assert.Empty(values[(client, "GitHub.GitHubRepositoryToken")]);
        }
    }

    [Theory]
    [InlineData(0, true, 12)]
    [InlineData(1, false, 1)]
    [InlineData(2, false, 2)]
    [InlineData(3, false, 3)]
    [InlineData(4, false, 4)]
    [InlineData(5, false, 5)]
    [InlineData(6, false, 6)]
    [InlineData(7, false, 7)]
    [InlineData(8, false, 8)]
    [InlineData(9, false, 9)]
    [InlineData(10, false, 10)]
    [InlineData(11, false, 11)]
    [InlineData(12, false, 12)]
    public void Patcher_CreatesAndSeedsSettingsAndPropagatesFailures(
        int failingPatch, bool expected, int patchCount)
    {
        var patcher = new SettingsPatcherStub(failingPatch);

        Assert.Equal(expected, IntegrationSettingsPatcher.Run(patcher));
        Assert.Equal("IntegrationSettings", patcher.System);
        Assert.Equal(patchCount, patcher.Sql.Count);
        Assert.Contains("CHARACTER SET ascii COLLATE ascii_bin", patcher.Sql[0]);
        Assert.Contains("CONSTRAINT `ck_settings_scope` CHECK", patcher.Sql[0]);
        Assert.Contains("'GitHub.AgentModel'", patcher.Sql[0]);
        Assert.Contains("`client` = 'shared' AND `name` NOT IN", patcher.Sql[0]);
        Assert.Contains("`client` IN ('aimanager', 'aiworker', 'aibuildpage') AND `name` IN", patcher.Sql[0]);
        if (patchCount == 12)
        {
            Assert.StartsWith("DELETE FROM `settings`", patcher.Sql[^1]);
            Assert.Contains("'Jira.JiraJql'", patcher.Sql[^1]);
        }
    }

    [Fact]
    public void Patcher_ReusesExistingMigrationHistoryWithoutRecreatingTablesOrReseeding()
    {
        var patcher = new HistoryPatcher();
        patcher.Applied.UnionWith([
            ("StartupDatabasePatcher", 1),
            ("StartupDatabasePatcher", 2),
            ("StartupDatabasePatcher", 3),
            ("StartupDatabasePatcher", 4),
            ("StartupDatabasePatcher", 5),
            ("IntegrationSettings", 1),
            ("IntegrationSettings", 2),
            ("IntegrationSettings", 3),
            ("IntegrationSettings", 4),
            ("IntegrationSettings", 5),
            ("IntegrationSettings", 6),
            ("IntegrationSettings", 7),
            ("IntegrationSettings", 8),
            ("IntegrationSettings", 9),
            ("IntegrationSettings", 10),
            ("IntegrationSettings", 11),
            ("IntegrationSettings", 12),
            ("WorkflowLabels", 1),
            ("WorkflowLabels", 2),
            ("WorkflowLabels", 3),
            ("WorkflowLabels", 4),
            ("WorkflowLabels", 5),
            ("WorkflowLabels", 6),
            ("AgentTasks", 1),
            ("ReviewCommentAttempts", 1),
            
            ("AgentTables", 1),
            ("AgentTables", 2),
            ("AgentTables", 3),
            ("AgentTables", 4),
            ("AgentTables", 5),
            ("AgentTables", 6),
            ("AgentTables", 7),
            ("AgentTables", 8),
            ("AgentTables", 9),
            ("AgentTables", 10),
            ("AgentTables", 11),
            ("AgentTables", 12),
            ("AgentTables", 13), ("AgentTables", 14), ("AgentTables", 15), ("AgentTables", 16), ("AgentTables", 17), ("AgentTables", 18), ("AgentTables", 19),
            ("AgentTables", 20), ("AgentTables", 21), ("AgentTables", 22), ("AgentTables", 23), ("AgentTables", 24), ("AgentTables", 25), ("AgentTables", 26), ("AgentTables", 27), ("AgentTables", 28), ("AgentTables", 29), ("AgentTables", 30), ("AgentTables", 31), ("AgentTables", 32),
            ("LegacyAgentCleanup", 1), ("LegacyAgentCleanup", 2), ("LegacyAgentCleanup", 3),
            ("LegacyAgentCleanup", 4), ("LegacyAgentCleanup", 5), ("LegacyAgentCleanup", 6),
            ("LegacyAgentCleanup", 7), ("LegacyAgentCleanup", 8),
            ("LlmModels", 1), ("LlmModels", 2), ("LlmModels", 3), ("LlmModels", 4),
            ("LlmProviders", 1), ("LlmProviders", 2), ("LlmProviders", 3), ("LlmProviders", 4), ("LlmProviders", 5), ("LlmProviders", 6), ("LlmProviders", 7), ("LlmProviders", 8),
            ("CapabilityRules", 1), ("CapabilityRules", 2), ("CapabilityRules", 3), ("CapabilityRules", 4),
            ("TaskTracker", 1), ("TaskTracker", 2), ("TaskTracker", 3), ("TaskTracker", 4), ("TaskTracker", 5), ("TaskTracker", 6), ("TaskTracker", 7), ("TaskTracker", 8), ("TaskTracker", 9), ("TaskTracker", 10), ("TaskTracker", 11), ("TaskTracker", 12), ("TaskTracker", 13), ("TaskTracker", 14), ("TaskTracker", 15), ("TaskTracker", 16), ("TaskTracker", 17), ("TaskTracker", 18), ("TaskTracker", 19), ("TaskTracker", 20), ("TaskTracker", 21), ("TaskTracker", 22), ("TaskTracker", 23), ("TaskTracker", 24), ("TaskTracker", 25), ("TaskTracker", 26), ("TaskTracker", 27),
            ("TaskTracker", 28), ("TaskTracker", 29), ("TaskTracker", 30),
            ("TaskCompletion", 1), ("TaskCompletion", 2),
            ("MergeCapability", 1), ("MergeCapability", 2), ("MergeCapability", 3), ("MergeCapability", 4), ("MergeCapability", 5), ("MergeCapability", 6), ("ManagerProjectAutoMerge", 1), ("AgentAllProjects", 1), ("TaskModeFlags", 1), ("TaskModeFlags", 2), ("TaskModeFlags", 3),
            ("IntegrationSettingsWaitingAlert", 1), ("IntegrationSettingsWaitingAlert", 2),
            ("IntegrationSettingsStatusOrder", 1),
            ("IntegrationSettingsStuckTask", 1), ("IntegrationSettingsStuckTask", 2),
            ("ProjectKey", 1), ("ProjectKey", 2), ("ProjectKey", 3), ("ProjectKey", 4), ("ProjectKey", 5), ("ProjectKey", 6), ("ProjectKey", 7), ("ProjectKey", 8), ("ProjectKey", 9), ("StepEnteredAt", 1), ("StepEnteredAt", 2), ("DoneTaskWaitingSince", 1), ("TaskTemplates", 1), ("ManagerProjectWebsite", 1), ("IntegrationSettingsReviewEnabled", 1), ("IntegrationSettingsSpeechLanguage", 1), ("IntegrationSettingsSpeechLanguage", 2), ("IntegrationSettingsCopilotReviewTimeout", 1), ("ManagerProjectReviewEnabled", 1), ("ManagerProjectReviewEnabled", 2), ("ManagerProjectSubTaskReviewEnabled", 1)]);

        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);

        patcher.Applied.Remove(("TaskTracker", 30));
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Equal([("TaskTracker", 30)], patcher.Executed);
        patcher.Executed.Clear();
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);

        patcher.Applied.Remove(("AgentTables", 22));
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Equal([("AgentTables", 22)], patcher.Executed);
        patcher.Executed.Clear();
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);

        patcher.Applied.Remove(("AgentTables", 20));
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Equal([("AgentTables", 20)], patcher.Executed);
        patcher.Executed.Clear();
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);
    }

    [Fact]
    public void AgentTaskPatcher_CreatesTableIdempotentlyAndPropagatesFailure()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(AgentTaskPatcher.Run(patcher));
        Assert.Equal("AgentTasks", patcher.System);
        var sql = Assert.Single(patcher.Sql);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `agent_tasks`", sql);
        foreach (var column in new[]
            { "`id`", "`project_key`", "`title`", "`description`", "`status`", "`jira_key`", "`created`", "`updated`" })
        {
            Assert.Contains(column, sql);
        }
        Assert.Contains("IN ('New', 'Created', 'Failed')", sql);

        Assert.False(AgentTaskPatcher.Run(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void ReviewCommentAttemptsPatcher_CreatesTableIdempotentlyAndPropagatesFailure()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(ReviewCommentAttemptsPatcher.Run(patcher));
        Assert.Equal("ReviewCommentAttempts", patcher.System);
        var sql = Assert.Single(patcher.Sql);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `review_comment_attempts`", sql);
        foreach (var column in new[]
            { "`id`", "`pull_request_id`", "`github_comment_id`", "`attempts`", "`status`",
              "`created`", "`updated`", "`last_error`" })
        {
            Assert.Contains(column, sql);
        }
        Assert.Contains("UNIQUE KEY `uq_review_comment_attempts_pr_comment` (`pull_request_id`, `github_comment_id`)", sql);
        Assert.Contains("REFERENCES `pull_requests` (`id`)", sql);

        Assert.False(ReviewCommentAttemptsPatcher.Run(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void WorkflowLabelPatcher_CreatesTableInsertsRowsAndDeletesLabelSettings()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(WorkflowLabelPatcher.Run(patcher));

        Assert.Equal("WorkflowLabels", patcher.System);
        Assert.Equal(6, patcher.Sql.Count);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `workflow_labels`", patcher.Sql[0]);
        var rows = Regex.Matches(patcher.Sql[1], @"\('(aimanager|aiworker|aidashboard)', '([^']+)', '([^']+)', '")
            .ToDictionary(match => (match.Groups[1].Value, match.Groups[2].Value), match => match.Groups[3].Value);
        Assert.Equal(9, rows.Count);
        Assert.DoesNotContain(rows.Keys, key => key.Item1 == "aidashboard");
        Assert.Equal("ai-manager-planned", rows[("aimanager", "PickupLabel")]);
        Assert.Equal("ai-agent-picked", rows[("aiworker", "PickupLabel")]);
        Assert.Equal("ai-agent-failed", rows[("aimanager", "FailureLabel")]);
        Assert.Equal("ai-agent-failed", rows[("aiworker", "FailureLabel")]);
        Assert.Equal("ai-analyzed", rows[("aimanager", "AnalyzedLabel")]);
        Assert.Equal("ai-analyzed", rows[("aiworker", "AnalyzedLabel")]);
        Assert.Equal("ai-needs-clarification", rows[("aimanager", "ClarificationLabel")]);
        Assert.Equal("ai-awaiting-approval", rows[("aimanager", "ApprovalLabel")]);
        Assert.Equal("ai-approved", rows[("aimanager", "ApprovedLabel")]);
        Assert.StartsWith("DELETE FROM `settings`", patcher.Sql[2]);
        foreach (var name in new[]
            {
                "JiraPickupLabel", "JiraAnalyzedLabel", "JiraFailureLabel",
                "JiraClarificationLabel", "JiraApprovalLabel", "JiraApprovedLabel"
            })
        {
            Assert.Contains($"'Jira.{name}'", patcher.Sql[2]);
        }

        Assert.Contains("SELECT 'aiclaudeworker' AS `agent_name`, `code_key`, `label_name`, `description`", patcher.Sql[3]);
        Assert.Contains(") AS `source`", patcher.Sql[3]);
        Assert.Contains("FROM `workflow_labels`", patcher.Sql[3]);
        Assert.Contains("WHERE `agent_name` = 'aiworker'", patcher.Sql[3]);
        Assert.Contains("('PickupLabel', 'FailureLabel', 'AnalyzedLabel')", patcher.Sql[3]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `label_name` = `workflow_labels`.`label_name`", patcher.Sql[3]);
    }

    [Fact]
    public void Patcher_CompletesPartiallyMigratedDatabaseOnlyOnce()
    {
        var patcher = new HistoryPatcher();
        patcher.Applied.Add(("StartupDatabasePatcher", 1));
        patcher.Applied.Add(("IntegrationSettings", 1));

        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Equal([
            ("StartupDatabasePatcher", 2),
            ("StartupDatabasePatcher", 3),
            ("StartupDatabasePatcher", 4),
            ("StartupDatabasePatcher", 5),
            ("IntegrationSettings", 2),
            ("IntegrationSettings", 3),
            ("IntegrationSettings", 4),
            ("IntegrationSettings", 5),
            ("IntegrationSettings", 6),
            ("IntegrationSettings", 7),
            ("IntegrationSettings", 8),
            ("IntegrationSettings", 9),
            ("IntegrationSettings", 10),
            ("IntegrationSettings", 11),
            ("IntegrationSettings", 12),
            ("WorkflowLabels", 1),
            ("WorkflowLabels", 2),
            ("WorkflowLabels", 3),
            ("WorkflowLabels", 4),
            ("WorkflowLabels", 5),
            ("WorkflowLabels", 6),
            ("AgentTasks", 1),
            ("ReviewCommentAttempts", 1),
            
            ("AgentTables", 1),
            ("AgentTables", 2),
            ("AgentTables", 3),
            ("AgentTables", 4),
            ("AgentTables", 5),
            ("AgentTables", 6),
            ("AgentTables", 7),
            ("AgentTables", 8),
            ("AgentTables", 9),
            ("AgentTables", 10),
            ("AgentTables", 11),
            ("AgentTables", 12),
            ("AgentTables", 13), ("AgentTables", 14), ("AgentTables", 15), ("AgentTables", 16), ("AgentTables", 17), ("AgentTables", 18), ("AgentTables", 19),
            ("AgentTables", 20), ("AgentTables", 21), ("AgentTables", 22), ("AgentTables", 23), ("AgentTables", 24), ("AgentTables", 25), ("AgentTables", 26), ("AgentTables", 27), ("AgentTables", 28), ("AgentTables", 29), ("AgentTables", 30), ("AgentTables", 31), ("AgentTables", 32),
            ("LegacyAgentCleanup", 1), ("LegacyAgentCleanup", 2), ("LegacyAgentCleanup", 3),
            ("LegacyAgentCleanup", 4), ("LegacyAgentCleanup", 5), ("LegacyAgentCleanup", 6),
            ("LegacyAgentCleanup", 7), ("LegacyAgentCleanup", 8),
            ("LlmModels", 1), ("LlmModels", 2), ("LlmModels", 3), ("LlmModels", 4),
            ("LlmProviders", 1), ("LlmProviders", 2), ("LlmProviders", 3), ("LlmProviders", 4), ("LlmProviders", 5), ("LlmProviders", 6), ("LlmProviders", 7), ("LlmProviders", 8),
            ("CapabilityRules", 1), ("CapabilityRules", 2), ("CapabilityRules", 3), ("CapabilityRules", 4),
            ("TaskTracker", 1), ("TaskTracker", 2), ("TaskTracker", 3), ("TaskTracker", 4), ("TaskTracker", 5), ("TaskTracker", 6), ("TaskTracker", 7), ("TaskTracker", 8), ("TaskTracker", 9), ("TaskTracker", 10), ("TaskTracker", 11), ("TaskTracker", 12), ("TaskTracker", 13), ("TaskTracker", 14), ("TaskTracker", 15), ("TaskTracker", 16), ("TaskTracker", 17), ("TaskTracker", 18), ("TaskTracker", 19), ("TaskTracker", 20), ("TaskTracker", 21), ("TaskTracker", 22), ("TaskTracker", 23), ("TaskTracker", 24), ("TaskTracker", 25), ("TaskTracker", 26), ("TaskTracker", 27),
            ("TaskTracker", 28), ("TaskTracker", 29), ("TaskTracker", 30),
            ("TaskCompletion", 1), ("TaskCompletion", 2),
            ("MergeCapability", 1), ("MergeCapability", 2), ("MergeCapability", 3), ("MergeCapability", 4), ("MergeCapability", 5), ("MergeCapability", 6), ("ManagerProjectAutoMerge", 1), ("AgentAllProjects", 1), ("TaskModeFlags", 1), ("TaskModeFlags", 2), ("TaskModeFlags", 3),
            ("IntegrationSettingsWaitingAlert", 1), ("IntegrationSettingsWaitingAlert", 2),
            ("IntegrationSettingsStatusOrder", 1),
            ("IntegrationSettingsStuckTask", 1), ("IntegrationSettingsStuckTask", 2),
            ("ProjectKey", 1), ("ProjectKey", 2), ("ProjectKey", 3), ("ProjectKey", 4), ("ProjectKey", 5), ("ProjectKey", 6), ("ProjectKey", 7), ("ProjectKey", 8), ("ProjectKey", 9), ("StepEnteredAt", 1), ("StepEnteredAt", 2), ("DoneTaskWaitingSince", 1), ("TaskTemplates", 1), ("ManagerProjectWebsite", 1), ("IntegrationSettingsReviewEnabled", 1), ("IntegrationSettingsSpeechLanguage", 1), ("IntegrationSettingsSpeechLanguage", 2), ("IntegrationSettingsCopilotReviewTimeout", 1), ("ManagerProjectReviewEnabled", 1), ("ManagerProjectReviewEnabled", 2), ("ManagerProjectSubTaskReviewEnabled", 1)], patcher.Executed);

        patcher.Executed.Clear();
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);
    }

    [Fact]
    public void WaitingAlertMinutes_AllowsTheNameAndDefaultsTo60()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunWaitingAlertMinutes(patcher));
        Assert.Equal("IntegrationSettingsWaitingAlert", patcher.System);
        Assert.Equal(2, patcher.Sql.Count);
        Assert.Contains("'Dashboard.WaitingAlertMinutes'", patcher.Sql[0]);
        Assert.Contains("('aidashboard', 'Dashboard.WaitingAlertMinutes', '60')", patcher.Sql[1]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[1]);
        Assert.False(IntegrationSettingsPatcher.RunWaitingAlertMinutes(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void StuckTaskMinutes_AllowsTheNameAndDefaultsTo10()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunStuckTaskMinutes(patcher));
        Assert.Equal("IntegrationSettingsStuckTask", patcher.System);
        Assert.Equal(2, patcher.Sql.Count);
        Assert.Contains("'Dashboard.StuckTaskMinutes'", patcher.Sql[0]);
        Assert.Contains("('aidashboard', 'Dashboard.StuckTaskMinutes', '10')", patcher.Sql[1]);
        Assert.False(IntegrationSettingsPatcher.RunStuckTaskMinutes(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void SpeechLanguage_AllowsTheNameKeepsEarlierKeysAndDefaultsToNbNo()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunSpeechLanguage(patcher));
        Assert.Equal("IntegrationSettingsSpeechLanguage", patcher.System);
        Assert.Equal(2, patcher.Sql.Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(patcher.Sql[0], "'Dashboard.SpeechLanguage'").Count);
        foreach (var key in new[] { "Dashboard.AiLabels", "Dashboard.ActiveStatuses", "Dashboard.CardLabels", "Dashboard.TeamName", "Dashboard.WaitingAlertMinutes", "Dashboard.StatusOrder", "Dashboard.StuckTaskMinutes" })
        {
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(patcher.Sql[0], $"'{key}'").Count);
        }
        Assert.Contains("('aidashboard', 'Dashboard.SpeechLanguage', 'nb-NO')", patcher.Sql[1]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[1]);
    }

    [Fact]
    public void SpeechLanguage_ReturnsFalseWhenPatchOneFails()
    {
        Assert.False(IntegrationSettingsPatcher.RunSpeechLanguage(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void ReviewEnabled_SeedsTrueAndKeepsExistingValue()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunReviewEnabled(patcher));
        Assert.Equal("IntegrationSettingsReviewEnabled", patcher.System);
        Assert.Single(patcher.Sql);
        Assert.Contains("('shared', 'GitHub.ReviewEnabled', 'true')", patcher.Sql[0]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[0]);
        Assert.DoesNotContain("ck_settings_scope", patcher.Sql[0]);
    }

    [Fact]
    public void ReviewEnabled_ReturnsFalseWhenThePatchFails()
    {
        Assert.False(IntegrationSettingsPatcher.RunReviewEnabled(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void ReviewEnabled_RunningTwiceIsSafe()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunReviewEnabled(patcher));
        Assert.True(IntegrationSettingsPatcher.RunReviewEnabled(patcher));
        Assert.Equal(2, patcher.Sql.Count);
        Assert.All(patcher.Sql, sql => Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", sql));
    }

    [Fact]
    public void CopilotReviewTimeout_SeedsFifteenAndKeepsExistingValue()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunCopilotReviewTimeout(patcher));
        Assert.Equal("IntegrationSettingsCopilotReviewTimeout", patcher.System);
        Assert.Single(patcher.Sql);
        Assert.Contains("('shared', 'GitHub.CopilotReviewTimeoutMinutes', '15')", patcher.Sql[0]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[0]);
        Assert.DoesNotContain("ck_settings_scope", patcher.Sql[0]);
    }

    [Fact]
    public void CopilotReviewTimeout_ReturnsFalseWhenThePatchFails()
    {
        Assert.False(IntegrationSettingsPatcher.RunCopilotReviewTimeout(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void StatusOrder_AllowsTheName()
    {
        var patcher = new SettingsPatcherStub(0);
        Assert.True(IntegrationSettingsPatcher.RunStatusOrder(patcher));
        Assert.Equal("IntegrationSettingsStatusOrder", patcher.System);
        Assert.Single(patcher.Sql);
        Assert.Contains("'Dashboard.StatusOrder'", patcher.Sql[0]);
        Assert.False(IntegrationSettingsPatcher.RunStatusOrder(new SettingsPatcherStub(1)));
    }

    [Fact]
    public void Patcher_UpgradesExistingPlansWithoutReapplyingOldPatches()
    {
        var patcher = new HistoryPatcher();
        patcher.Applied.UnionWith([
            ("StartupDatabasePatcher", 1), ("StartupDatabasePatcher", 2), ("StartupDatabasePatcher", 3),
            ("StartupDatabasePatcher", 4), ("StartupDatabasePatcher", 5),
            ("IntegrationSettings", 1), ("IntegrationSettings", 2)]);

        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Equal([
            ("IntegrationSettings", 3), ("IntegrationSettings", 4), ("IntegrationSettings", 5),
            ("IntegrationSettings", 6), ("IntegrationSettings", 7), ("IntegrationSettings", 8),
            ("IntegrationSettings", 9), ("IntegrationSettings", 10), ("IntegrationSettings", 11),
            ("IntegrationSettings", 12),
            ("WorkflowLabels", 1), ("WorkflowLabels", 2), ("WorkflowLabels", 3), ("WorkflowLabels", 4),
            ("WorkflowLabels", 5),
            ("WorkflowLabels", 6),
            ("AgentTasks", 1),
            ("ReviewCommentAttempts", 1),
            
            ("AgentTables", 1),
            ("AgentTables", 2),
            ("AgentTables", 3),
            ("AgentTables", 4),
            ("AgentTables", 5),
            ("AgentTables", 6),
            ("AgentTables", 7),
            ("AgentTables", 8),
            ("AgentTables", 9),
            ("AgentTables", 10),
            ("AgentTables", 11),
            ("AgentTables", 12),
            ("AgentTables", 13), ("AgentTables", 14), ("AgentTables", 15), ("AgentTables", 16), ("AgentTables", 17), ("AgentTables", 18), ("AgentTables", 19),
            ("AgentTables", 20), ("AgentTables", 21), ("AgentTables", 22), ("AgentTables", 23), ("AgentTables", 24), ("AgentTables", 25), ("AgentTables", 26), ("AgentTables", 27), ("AgentTables", 28), ("AgentTables", 29), ("AgentTables", 30), ("AgentTables", 31), ("AgentTables", 32),
            ("LegacyAgentCleanup", 1), ("LegacyAgentCleanup", 2), ("LegacyAgentCleanup", 3),
            ("LegacyAgentCleanup", 4), ("LegacyAgentCleanup", 5), ("LegacyAgentCleanup", 6),
            ("LegacyAgentCleanup", 7), ("LegacyAgentCleanup", 8),
            ("LlmModels", 1), ("LlmModels", 2), ("LlmModels", 3), ("LlmModels", 4),
            ("LlmProviders", 1), ("LlmProviders", 2), ("LlmProviders", 3), ("LlmProviders", 4), ("LlmProviders", 5), ("LlmProviders", 6), ("LlmProviders", 7), ("LlmProviders", 8),
            ("CapabilityRules", 1), ("CapabilityRules", 2), ("CapabilityRules", 3), ("CapabilityRules", 4),
            ("TaskTracker", 1), ("TaskTracker", 2), ("TaskTracker", 3), ("TaskTracker", 4), ("TaskTracker", 5), ("TaskTracker", 6), ("TaskTracker", 7), ("TaskTracker", 8), ("TaskTracker", 9), ("TaskTracker", 10), ("TaskTracker", 11), ("TaskTracker", 12), ("TaskTracker", 13), ("TaskTracker", 14), ("TaskTracker", 15), ("TaskTracker", 16), ("TaskTracker", 17), ("TaskTracker", 18), ("TaskTracker", 19), ("TaskTracker", 20), ("TaskTracker", 21), ("TaskTracker", 22), ("TaskTracker", 23), ("TaskTracker", 24), ("TaskTracker", 25), ("TaskTracker", 26), ("TaskTracker", 27),
            ("TaskTracker", 28), ("TaskTracker", 29), ("TaskTracker", 30),
            ("TaskCompletion", 1), ("TaskCompletion", 2),
            ("MergeCapability", 1), ("MergeCapability", 2), ("MergeCapability", 3), ("MergeCapability", 4), ("MergeCapability", 5), ("MergeCapability", 6), ("ManagerProjectAutoMerge", 1), ("AgentAllProjects", 1), ("TaskModeFlags", 1), ("TaskModeFlags", 2), ("TaskModeFlags", 3),
            ("IntegrationSettingsWaitingAlert", 1), ("IntegrationSettingsWaitingAlert", 2),
            ("IntegrationSettingsStatusOrder", 1),
            ("IntegrationSettingsStuckTask", 1), ("IntegrationSettingsStuckTask", 2),
            ("ProjectKey", 1), ("ProjectKey", 2), ("ProjectKey", 3), ("ProjectKey", 4), ("ProjectKey", 5), ("ProjectKey", 6), ("ProjectKey", 7), ("ProjectKey", 8), ("ProjectKey", 9), ("StepEnteredAt", 1), ("StepEnteredAt", 2), ("DoneTaskWaitingSince", 1), ("TaskTemplates", 1), ("ManagerProjectWebsite", 1), ("IntegrationSettingsReviewEnabled", 1), ("IntegrationSettingsSpeechLanguage", 1), ("IntegrationSettingsSpeechLanguage", 2), ("IntegrationSettingsCopilotReviewTimeout", 1), ("ManagerProjectReviewEnabled", 1), ("ManagerProjectReviewEnabled", 2), ("ManagerProjectSubTaskReviewEnabled", 1)], patcher.Executed);
        patcher.Executed.Clear();
        Assert.True(new AiDatabasePatcher(patcher).RunPatcher());
        Assert.Empty(patcher.Executed);
    }

    private sealed class HistoryPatcher : IDBPatcher
    {
        public HashSet<(string, int)> Applied { get; } = [];
        public List<(string, int)> Executed { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) { }
        public bool Patch(string system, int patchId, string sql)
        {
            if (Applied.Add((system, patchId)))
            {
                Executed.Add((system, patchId));
            }
            return true;
        }
        public bool Successful() => true;
    }

    private sealed class SettingsPatcherStub(int failingPatch) : IDBPatcher
    {
        private bool _successful = true;
        public string? System { get; private set; }
        public List<string> Sql { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;
        public bool Patch(string system, int patchId, string sql)
        {
            Assert.Equal(System, system);
            Sql.Add(sql);
            _successful = patchId != failingPatch;
            return _successful;
        }
        public bool Successful() => _successful;
    }
}
