using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class AgentTablesPatcherTests
{
    [Fact]
    public void Patcher_CreatesAllAgentTablesIdempotentlyWithAgentIdColumns()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal("AgentTables", patcher.System);
        Assert.Equal(32, patcher.Sql.Count);
        string[] tables =
        [
            "agent_definitions", "agent_capabilities", "agent_projects",
            "agent_plans", "agent_pull_requests", "agent_review_attempts"
        ];
        for (var i = 0; i < tables.Length; i++)
        {
            Assert.Contains($"CREATE TABLE IF NOT EXISTS `{tables[i]}`", patcher.Sql[i]);
        }

        Assert.Contains("ENUM('Claude', 'Copilot')", patcher.Sql[0]);
        Assert.Contains("`deleted_at` DATETIME NULL", patcher.Sql[0]);
        Assert.Contains("ENUM('Jira', 'Planning', 'Builder', 'Review')", patcher.Sql[1]);
        Assert.Contains("PRIMARY KEY (`agent_id`, `capability`)", patcher.Sql[1]);
        Assert.Contains("PRIMARY KEY (`agent_id`, `project_key`)", patcher.Sql[2]);
        Assert.Contains("REFERENCES `manager_projects` (`project_key`) ON DELETE CASCADE", patcher.Sql[2]);
        foreach (var column in new[] { "`agent_id` BIGINT NOT NULL", "`plan` LONGTEXT NOT NULL",
            "`requirements_hash` CHAR(64) NULL", "`source_updated` VARCHAR(64) NULL" })
        {
            Assert.Contains(column, patcher.Sql[3]);
        }
        Assert.Contains("`agent_id` BIGINT NOT NULL", patcher.Sql[4]);
        Assert.Contains("UNIQUE KEY `uq_agent_pull_requests_pr_url`", patcher.Sql[4]);
        Assert.Contains("`agent_id` BIGINT NOT NULL", patcher.Sql[5]);
        Assert.Contains("REFERENCES `agent_pull_requests` (`id`) ON DELETE CASCADE", patcher.Sql[5]);
        Assert.DoesNotContain(patcher.Sql, sql => sql.Contains("DROP TABLE") || sql.Contains("`manager_plans`"));
    }

    [Fact]
    public void Patcher_SeedsDefaultAgentCapabilitiesSettingsAndIsInsertSafe()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Contains("SELECT 'aiAgent'", patcher.Sql[6]);
        Assert.Contains("'Claude', FALSE", patcher.Sql[6]);
        Assert.Contains("WHERE NOT EXISTS", patcher.Sql[6]);
        Assert.Contains("INSERT IGNORE INTO `agent_capabilities`", patcher.Sql[7]);
        foreach (var capability in new[] { "'Jira'", "'Planning'", "'Builder'", "'Review'" })
        {
            Assert.Contains(capability, patcher.Sql[7]);
        }
        Assert.DoesNotContain("TRUE", patcher.Sql[7]);
        Assert.Contains("`client` = 'aiagent' AND `name` IN", patcher.Sql[8]);
        Assert.Contains("`client` = 'aiclaudeworker' AND `name` IN", patcher.Sql[8]);
        Assert.Contains("('aiagent', 'GitHub.GitHubRepositoryToken', '')", patcher.Sql[9]);
        Assert.Contains("('aiagent', 'Claude.AnthropicApiKey', '')", patcher.Sql[9]);
        Assert.Contains("ON DUPLICATE KEY UPDATE `value` = `settings`.`value`", patcher.Sql[9]);
    }

    [Fact]
    public void Patcher_SeedsDashboardAiLabels()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Contains("'Dashboard.AiLabels'", patcher.Sql[11]);
        Assert.Contains("`client` = 'aidashboard' AND `name` = 'Dashboard.AiLabels'", patcher.Sql[11]);
        Assert.Contains("('aidashboard', 'Dashboard.AiLabels',", patcher.Sql[12]);
        Assert.Contains("aiagent-picked", patcher.Sql[12]);
    }

    [Fact]
    public void Patcher_AllowsDashboardActiveStatuses()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Contains("'Dashboard.ActiveStatuses'", patcher.Sql[14]);
        Assert.Contains("`client` = 'aidashboard' AND `name` IN ('Dashboard.AiLabels', 'Dashboard.ActiveStatuses')", patcher.Sql[14]);
    }

    [Fact]
    public void Patcher_AllowsDashboardCardLabels()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Contains("'Dashboard.ActiveStatuses', 'Dashboard.CardLabels'", patcher.Sql[15]);
        Assert.Contains("('Dashboard.AiLabels', 'Dashboard.ActiveStatuses', 'Dashboard.CardLabels')", patcher.Sql[15]);
    }

    [Fact]
    public void Patcher_AllowsDashboardTeamNameLast()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(18, patcher.Numbers[17]);
        var sql = patcher.Sql[17];
        Assert.Contains("'Dashboard.CardLabels', 'Dashboard.TeamName'))", sql);
        Assert.Contains("'Dashboard.TeamName')", sql);
    }

    [Fact]
    public void Patcher_CreatesAgentRunsTableLast()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(17, patcher.Numbers[16]);
        var sql = patcher.Sql[16];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `agent_runs`", sql);
        Assert.Contains("`id` BIGINT NOT NULL AUTO_INCREMENT", sql);
        Assert.Contains("`capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NOT NULL", sql);
        Assert.Contains("`outcome` ENUM('Succeeded', 'Failed') NULL", sql);
        Assert.Contains("`failure_reason` TEXT NULL", sql);
        Assert.Contains("`cost_usd` DECIMAL(12,6) NULL", sql);
        foreach (var column in new[] { "issue_key", "model", "finished_at", "llm_duration_ms", "input_tokens",
            "output_tokens", "cache_read_tokens", "cache_write_tokens", "tool_calls", "num_turns" })
        {
            Assert.Matches($"`{column}` \\w+(\\(\\d+\\))? NULL", sql);
        }
        Assert.Contains("(`agent_id`, `started_at`)", sql);
        Assert.Contains("FOREIGN KEY (`agent_id`)", sql);
        Assert.Contains("REFERENCES `agent_definitions` (`id`)", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void Patcher_AddsAgentStatusWithoutCascade()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(11, patcher.Numbers[10]);
        Assert.Equal(20, patcher.Numbers[19]);
        var sql = patcher.Sql[10];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `agent_status`", sql);
        Assert.Contains("ENUM('Idle', 'Running', 'Error', 'Disabled')", sql);
        Assert.Contains("`current_issue_key` VARCHAR(255) NULL", sql);
        Assert.Contains("`current_capability` ENUM('Jira', 'Planning', 'Builder', 'Review') NULL", sql);
        Assert.Contains("`heartbeat_at` DATETIME NULL", sql);
        Assert.Contains("PRIMARY KEY (`agent_id`)", sql);
        Assert.Contains("REFERENCES `agent_definitions` (`id`)", sql);
        Assert.DoesNotContain("ON DELETE CASCADE", sql);
    }

    [Fact]
    public void Patcher_AddsLastErrorColumnsIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(19, patcher.Numbers[18]);
        var sql = patcher.Sql[18];
        Assert.Contains("ALTER TABLE `agent_status`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `last_error_at` DATETIME NULL", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `last_error_capability` VARCHAR(32) NULL", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `last_error_issue_key` VARCHAR(255) NULL", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `last_error_message` VARCHAR(300) NULL", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void Patcher_AddsHumanGatedColumnsFailClosed()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(21, patcher.Numbers[20]);
        var sql = patcher.Sql[20];
        Assert.Contains("ALTER TABLE `agent_plans`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `human_gated` TINYINT(1) NOT NULL DEFAULT 1", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `human_gated_reason` VARCHAR(32) NULL", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void Patcher_CreatesRateLimitsTableIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(22, patcher.Numbers[21]);
        var sql = patcher.Sql[21];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `llm_rate_limits`", sql);
        foreach (var column in new[] { "`provider` VARCHAR(32) NOT NULL", "`window_name` VARCHAR(32) NOT NULL",
            "`utilization` DOUBLE NOT NULL", "`resets_at` DATETIME NULL", "`measured_at` DATETIME NOT NULL",
            "`budget` DOUBLE NULL", "`calibrated_at` DATETIME NULL" })
        {
            Assert.Contains(column, sql);
        }
        Assert.Contains("PRIMARY KEY (`provider`, `window_name`)", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void WorkflowLabelPatcher_SeedsAiAgentLabels()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(WorkflowLabelPatcher.Run(patcher));
        var sql = patcher.Sql[4];
        foreach (var label in new[] { "aiagent-picked", "aiagent-failed", "aiagent-analyzed",
            "aiagent-planned", "aiagent-ignored" })
        {
            Assert.Contains($"'{label}'", sql);
        }
        Assert.Contains("ON DUPLICATE KEY UPDATE", sql);
    }

    [Fact]
    public void WorkflowLabelPatcher_SeedsMergeRequestedLabelIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(WorkflowLabelPatcher.Run(patcher));
        var sql = patcher.Sql[5];
        Assert.Contains("('aiagent', 'MergeRequestedLabel', 'aiagent-merge-requested',", sql);
        Assert.Contains("ON DUPLICATE KEY UPDATE `label_name` = `workflow_labels`.`label_name`", sql);
        Assert.DoesNotContain("DELETE", sql);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    public void Patcher_StopsAtFailingPatch(int failingPatch)
    {
        var patcher = new RecordingPatcher(failingPatch);
        Assert.False(AgentTablesPatcher.Run(patcher));
        Assert.Equal(failingPatch, patcher.Sql.Count);
    }

    [Fact]
    public void Patcher_AddsShutdownAndAgentInstancesTablesIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        var shutdown = patcher.Sql[26];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `system_shutdown`", shutdown);
        Assert.Contains("ENUM('requested', 'restarted')", shutdown);
        Assert.Contains("DATETIME(6)", shutdown);
        Assert.DoesNotContain("DROP", shutdown);

        var instances = patcher.Sql[27];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `agent_instances`", instances);
        Assert.Contains("PRIMARY KEY (`instance`)", instances);
        Assert.Contains("ENUM('Running', 'ShuttingDown', 'Stopped')", instances);
        Assert.DoesNotContain("DROP", instances);
    }

    [Fact]
    public void Patcher_AddsPollIntervalWithDefaultAndCheckIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(24, patcher.Numbers[23]);
        var sql = patcher.Sql[23];
        Assert.Contains("ALTER TABLE `agent_definitions`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `poll_interval_seconds` INT NOT NULL DEFAULT 30", sql);
        Assert.Contains("DROP CONSTRAINT IF EXISTS `ck_agent_definitions_poll_interval`", sql);
        Assert.Contains("ADD CONSTRAINT `ck_agent_definitions_poll_interval`", sql);
        Assert.Contains("CHECK (`poll_interval_seconds` BETWEEN 5 AND 86400)", sql);
        Assert.DoesNotContain("ADD CONSTRAINT IF NOT EXISTS", sql);
    }

    [Fact]
    public void Patcher_AddsSortOrderColumnAndBackfillsByNameAndId()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Contains("ADD COLUMN IF NOT EXISTS `sort_order` INT NULL", patcher.Sql[24]);
        Assert.Contains("ROW_NUMBER() OVER (ORDER BY `name`, `id`) - 1", patcher.Sql[25]);
        Assert.Contains("WHERE `a`.`sort_order` IS NULL", patcher.Sql[25]);
    }

    [Fact]
    public void Patcher_AddsAutoMergeBlockedColumnIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(23, patcher.Numbers[22]);
        var sql = patcher.Sql[22];
        Assert.Contains("ALTER TABLE `agent_pull_requests`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `auto_merge_blocked` VARCHAR(300) NULL", sql);
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void Patcher_AddsPullRequestStateIdempotentlyWithoutRewritingExistingRows()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(20, patcher.Numbers[19]);
        var sql = patcher.Sql[19];
        Assert.Contains("ALTER TABLE `agent_pull_requests`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `state` ENUM('Open', 'Merged', 'Closed') NOT NULL DEFAULT 'Open'", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `state_updated` DATETIME NULL", sql);
        Assert.Contains("ADD INDEX IF NOT EXISTS `ix_agent_pull_requests_state` (`state`)", sql);
        Assert.DoesNotContain("UPDATE", sql);
        Assert.DoesNotContain("DROP", sql);
        // The original agent_pull_requests definition keeps its unique key and index.
        Assert.Contains("UNIQUE KEY `uq_agent_pull_requests_pr_url`", patcher.Sql[4]);
        Assert.Contains("KEY `ix_agent_pull_requests_jira_key` (`jira_key`)", patcher.Sql[4]);
    }

    [Fact]
    public void Patcher_AddsSystemPauseTableAndPausedStateAfterExistingPatches()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        // Existing patch numbers are positional and unchanged.
        Assert.Equal(27, patcher.Numbers[26]);
        Assert.Equal(28, patcher.Numbers[27]);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `system_shutdown`", patcher.Sql[26]);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `agent_instances`", patcher.Sql[27]);
        Assert.Contains("ENUM('Running', 'ShuttingDown', 'Stopped')", patcher.Sql[27]);

        Assert.Equal(29, patcher.Numbers[28]);
        var pause = patcher.Sql[28];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `system_pause`", pause);
        foreach (var column in new[] { "`id` BIGINT NOT NULL AUTO_INCREMENT",
            "`paused_at` DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)", "`paused_by` VARCHAR(255) NULL",
            "`resumed_at` DATETIME(6) NULL", "`resumed_by` VARCHAR(255) NULL", "PRIMARY KEY (`id`)" })
        {
            Assert.Contains(column, pause);
        }
        Assert.DoesNotContain("DROP", pause);

        Assert.Equal(30, patcher.Numbers[29]);
        var state = patcher.Sql[29];
        Assert.Contains("ALTER TABLE `agent_instances` MODIFY `state`", state);
        Assert.Contains("ENUM('Running', 'ShuttingDown', 'Stopped', 'Paused') NOT NULL DEFAULT 'Running'", state);
        Assert.DoesNotContain("DROP", state);
    }

    [Fact]
    public void Patcher_RunningTwiceStaysIdempotent()
    {
        var first = new RecordingPatcher(0);
        var second = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(first));
        Assert.True(AgentTablesPatcher.Run(second));

        Assert.Equal(first.Sql, second.Sql);
        Assert.Equal(first.Numbers, second.Numbers);
        Assert.Contains("IF NOT EXISTS", first.Sql[28]);
        Assert.StartsWith("ALTER TABLE `agent_instances` MODIFY", first.Sql[29].TrimStart());
    }

    [Fact]
    public void Patcher_AddsMergeCommitColumnsIdempotently()
    {
        var first = new RecordingPatcher(0);
        var second = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(first));
        Assert.True(AgentTablesPatcher.Run(second));

        Assert.Equal(32, first.Numbers[^1]);
        var sql = first.Sql[^1];
        Assert.Contains("ALTER TABLE `agent_pull_requests`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `merge_commit_sha` CHAR(40) NULL", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `merge_base_ref` VARCHAR(255) NULL", sql);
        Assert.DoesNotContain("DROP", sql);
        Assert.Equal(first.Sql, second.Sql);
    }

    [Fact]
    public void Patcher_AddsLlmProbeRequestsTableWithStatusEnumAndIndex()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(patcher));

        Assert.Equal(31, patcher.Numbers[30]);
        var sql = patcher.Sql[30];
        Assert.Contains("CREATE TABLE IF NOT EXISTS `llm_probe_requests`", sql);
        foreach (var column in new[] { "`id` BIGINT NOT NULL AUTO_INCREMENT", "`provider` VARCHAR(32) NOT NULL",
            "`requested_at` DATETIME(6) NOT NULL", "`requested_by` VARCHAR(255) NULL",
            "`claimed_by` VARCHAR(255) NULL", "`claimed_at` DATETIME(6) NULL", "`completed_at` DATETIME(6) NULL",
            "`status` ENUM('pending','running','done','failed','busy') NOT NULL DEFAULT 'pending'",
            "`error` VARCHAR(300) NULL", "PRIMARY KEY (`id`)",
            "KEY `ix_llm_probe_requests_status_requested` (`status`, `requested_at`)" })
        {
            Assert.Contains(column, sql);
        }
        Assert.DoesNotContain("DROP", sql);
    }

    [Fact]
    public void Patcher_LlmProbeRequestsPatchIsIdempotentWhenRunTwice()
    {
        var first = new RecordingPatcher(0);
        var second = new RecordingPatcher(0);
        Assert.True(AgentTablesPatcher.Run(first));
        Assert.True(AgentTablesPatcher.Run(second));

        Assert.Equal(first.Sql[30], second.Sql[30]);
        Assert.StartsWith("CREATE TABLE IF NOT EXISTS `llm_probe_requests`", first.Sql[30].TrimStart());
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
