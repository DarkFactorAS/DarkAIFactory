using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class TaskTrackerPatcherTests
{
    [Fact]
    public void Patcher_CreatesFlowStepsFlagsAndTaskTables()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(patcher));

        Assert.Equal("TaskTracker", patcher.System);
        Assert.Equal(Enumerable.Range(1, 30), patcher.Numbers);
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `task_flow_steps`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `task_flags`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `agent_task_flags`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `agent_task_comments`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `agent_task_links`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("CREATE TABLE IF NOT EXISTS `task_key_counters`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("ADD COLUMN IF NOT EXISTS `task_key`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("ADD COLUMN IF NOT EXISTS `author_type`") && sql.Contains("`reply_to_id`"));
        Assert.Contains(patcher.Sql, sql => sql.Contains("ADD COLUMN IF NOT EXISTS `blocker_managed` BOOLEAN NOT NULL DEFAULT FALSE"));
    }

    [Fact]
    public void Patcher_SeedsTheFlowWithJiraStatusesFromSettings()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(patcher));

        var seed = patcher.Sql.Single(sql => sql.StartsWith("INSERT IGNORE INTO `task_flow_steps`", StringComparison.Ordinal));
        Assert.Contains("('Selected', 'Selected for Development',", seed);
        Assert.Contains("'Jira.JiraStatusName'", seed);
        Assert.Contains("'Done', 'PullRequestsMerged'", seed);
        Assert.Contains("'Selected', 'BlockersDone'", seed);
        Assert.Single(TaskTrackerPatcher.Steps, step => step.IsInitial);
        Assert.Single(TaskTrackerPatcher.Steps, step => step.Category == "Done");
        Assert.All(TaskTrackerPatcher.Steps.Where(step => step.AutoAdvanceTo is not null),
            step => Assert.Contains(TaskTrackerPatcher.Steps, target => target.Key == step.AutoAdvanceTo));
    }

    [Fact]
    public void Patcher_SeedsEveryWorkflowLabelAsFlag()
    {
        Assert.Equal(
            TaskTrackerPatcher.Flags.Length,
            TaskTrackerPatcher.Flags.Select(flag => flag.Key).Distinct(StringComparer.Ordinal).Count());
        foreach (var label in new[]
                 {
                     "aiagent-picked", "aiagent-failed", "aiagent-ignored", "aiagent-analyzed", "aiagent-planned",
                     "aiagent-needs-clarification", "aiagent-awaiting-approval", "aiagent-approved",
                     "aiagent-merge-requested", "aiagent-ready-to-merge", "aiagent-needs-closer-look",
                     "aiagent-pr-tracking-pending", "aiagent-wontfix"
                 })
        {
            Assert.Contains(TaskTrackerPatcher.Flags, flag => flag.Key == label && flag.Name.Length > 0);
        }
    }

    [Fact]
    public void Patcher_GatesExistingJiraTasksUntilTheirLabelsAreImported()
    {
        var patcher = new RecordingPatcher(0);

        Assert.True(TaskTrackerPatcher.Run(patcher));

        var labelSyncPatch = patcher.Sql[26];
        Assert.Contains("ADD COLUMN IF NOT EXISTS `jira_labels_synced` BOOLEAN NOT NULL DEFAULT TRUE", labelSyncPatch);
        Assert.Contains("UPDATE `agent_tasks` SET `jira_labels_synced` = FALSE WHERE `jira_key` IS NOT NULL", labelSyncPatch);
    }

    [Fact]
    public void Patcher_AddsScrumMasterAndCarriesTheJiraCapabilityOver()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(patcher));

        foreach (var table in new[] { "agent_capabilities", "agent_status", "agent_runs", "capability_rulesets" })
        {
            Assert.Contains(patcher.Sql, sql =>
                sql.Contains($"ALTER TABLE `{table}`") && sql.Contains("'ScrumMaster'"));
        }

        Assert.Contains(patcher.Sql, sql =>
            sql.Contains("SELECT `agent_id`, 'ScrumMaster', `enabled` FROM `agent_capabilities` WHERE `capability` = 'Jira'"));
    }

    [Fact]
    public void Patcher_AddsNullableWaitingSinceColumnWithoutBackfill()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(patcher));

        var patch = patcher.Sql[28];
        // (1) the column is added to agent_tasks; (3) IF NOT EXISTS makes a second run a no-op.
        Assert.Contains("ALTER TABLE `agent_tasks`", patch);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `waiting_since` DATETIME NULL", patch);
        // (2) existing rows stay NULL: no default and no backfill.
        Assert.DoesNotContain("DEFAULT", patch, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(patcher.Sql, sql => sql.Contains("`waiting_since` =", StringComparison.Ordinal));

        var second = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(second));
        Assert.True(TaskTrackerPatcher.Run(second));
        Assert.Equal(patcher.Sql[28], second.Sql[28]);
    }

    [Fact]
    public void Run_AddsIdempotentLinkOriginColumn()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(patcher));
        var patch = patcher.Sql[^1];
        Assert.Contains("ALTER TABLE `agent_task_links`", patch);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `origin` ENUM('manual','queue') NOT NULL DEFAULT 'manual'", patch);

        var second = new RecordingPatcher(0);
        Assert.True(TaskTrackerPatcher.Run(second));
        Assert.Equal(patch, second.Sql[^1]);
    }

    [Fact]
    public void Patcher_StopsAtTheFirstFailure()
    {
        var patcher = new RecordingPatcher(3);
        Assert.False(TaskTrackerPatcher.Run(patcher));
        Assert.Equal([1, 2, 3], patcher.Numbers);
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
