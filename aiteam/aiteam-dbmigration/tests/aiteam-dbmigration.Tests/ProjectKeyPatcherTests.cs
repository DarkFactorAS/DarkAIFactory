using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class ProjectKeyPatcherTests
{
    [Fact]
    public void Patcher_RunsAllStepsInOrder()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ProjectKeyPatcher.Run(patcher));

        Assert.Equal("ProjectKey", patcher.System);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9], patcher.PatchIds);
    }

    [Fact]
    public void Patcher_AddsUpdateCascadeOnce()
    {
        var sql = Sql();

        Assert.Contains("ON DELETE CASCADE ON UPDATE CASCADE", sql[8]);
        Assert.Contains("`UPDATE_RULE` = 'CASCADE'", sql[8]);
        Assert.Contains("DROP FOREIGN KEY IF EXISTS `fk_agent_projects_manager_project`", sql[8]);
        Assert.Contains("ADD CONSTRAINT `fk_agent_projects_project_key`", sql[8]);
        Assert.Contains("ADD CONSTRAINT `fk_agent_tasks_project_key`", sql[8]);
        Assert.DoesNotContain("CURSOR", sql[8]);
        Assert.DoesNotContain("EXECUTE IMMEDIATE", sql[8]);
    }

    [Fact]
    public void Patcher_RenamesOnlyWhereProjectKeyIsMissing_SoSecondRunDoesNothing()
    {
        var sql = Sql();

        Assert.Contains("`TABLE_NAME` = 'manager_projects'", sql[0]);
        Assert.Contains("`COLUMN_NAME` = 'jira_project_key'", sql[0]);
        Assert.Contains("NOT EXISTS", sql[0]);
        Assert.Contains("`COLUMN_NAME` = 'project_key'", sql[0]);
        Assert.Contains("ALTER TABLE `manager_projects` RENAME COLUMN `jira_project_key` TO `project_key`", sql[0]);
        Assert.DoesNotContain("CURSOR", sql[0]);
        Assert.DoesNotContain("EXECUTE IMMEDIATE", sql[0]);
        Assert.Contains("`IS_NULLABLE` = 'YES'", sql[1]);
        Assert.Contains("MODIFY COLUMN `project_key` VARCHAR(255) NOT NULL", sql[1]);
    }

    [Fact]
    public void Patcher_AddsNullableJiraProjectKeyBackfilledAndUniqueProjectKey()
    {
        var sql = Sql();

        Assert.Contains("ADD COLUMN IF NOT EXISTS `jira_project_key` VARCHAR(255) NULL", sql[2]);
        Assert.Contains("SET `jira_project_key` = `project_key` WHERE `jira_project_key` IS NULL", sql[3]);
        Assert.Contains("`NON_UNIQUE` = 0", sql[4]);
        Assert.Contains("UNIQUE (`project_key`)", sql[4]);
        Assert.StartsWith("BEGIN NOT ATOMIC", sql[4]);
    }

    [Fact]
    public void Patcher_DeletesAndLogsOrphansBeforeAddingCascadingForeignKeys()
    {
        var sql = Sql();

        Assert.Contains("CREATE TABLE IF NOT EXISTS `project_key_migration_log`", sql[5]);
        Assert.Contains("DELETE FROM `", sql[6]);
        Assert.Contains("NOT EXISTS (SELECT 1 FROM `manager_projects`", sql[6]);
        Assert.Contains("INSERT INTO `project_key_migration_log`", sql[6]);
        Assert.Contains("DELETE FROM `agent_projects`", sql[6]);
        Assert.Contains("DELETE FROM `agent_tasks`", sql[6]);
        Assert.Contains("VALUES ('agent_tasks', deleted)", sql[6]);
        Assert.DoesNotContain("CURSOR", sql[6]);
        Assert.DoesNotContain("EXECUTE IMMEDIATE", sql[6]);
        Assert.Contains("FOREIGN KEY (`project_key`)", sql[7]);
        Assert.Contains("REFERENCES `manager_projects` (`project_key`)", sql[7]);
        Assert.Contains("ON DELETE CASCADE", sql[7]);
        Assert.Contains("`DELETE_RULE` = 'CASCADE'", sql[7]);
        Assert.Contains("ALTER TABLE `agent_projects` DROP FOREIGN KEY IF EXISTS `fk_agent_projects_manager_project`", sql[7]);
        Assert.Contains("ALTER TABLE `agent_projects` ADD CONSTRAINT `fk_agent_projects_project_key`", sql[7]);
        Assert.Contains("ALTER TABLE `agent_tasks` ADD CONSTRAINT `fk_agent_tasks_project_key`", sql[7]);
        Assert.DoesNotContain("CURSOR", sql[7]);
        Assert.DoesNotContain("EXECUTE IMMEDIATE", sql[7]);
    }

    [Fact]
    public void Patcher_StopsAndReportsFailure()
    {
        var patcher = new RecordingPatcher(succeed: false);

        Assert.False(ProjectKeyPatcher.Run(patcher));
        Assert.Single(patcher.PatchIds);
    }

    [Fact]
    public void AgentProjectsSchema_UsesAvailableParentKeyWithCascadingForeignKey()
    {
        var agentTables = new RecordingPatcher(succeed: true);
        Assert.True(AgentTablesPatcher.Run(agentTables));
        var agentProjects = agentTables.Sql[2];
        Assert.Contains("`project_key` VARCHAR(255) NOT NULL", agentProjects);
        Assert.Contains("`COLUMN_NAME` = 'project_key'", agentProjects);
        Assert.Contains("REFERENCES `manager_projects` (`project_key`) ON DELETE CASCADE", agentProjects);
        Assert.Contains("REFERENCES `manager_projects` (`jira_project_key`) ON DELETE CASCADE", agentProjects);
        Assert.True(agentProjects.IndexOf("`COLUMN_NAME` = 'project_key'", StringComparison.Ordinal)
            < agentProjects.IndexOf("REFERENCES `manager_projects` (`project_key`)", StringComparison.Ordinal));
        Assert.True(agentProjects.IndexOf("REFERENCES `manager_projects` (`project_key`)", StringComparison.Ordinal)
            < agentProjects.IndexOf("ELSE", StringComparison.Ordinal));
        Assert.True(agentProjects.IndexOf("ELSE", StringComparison.Ordinal)
            < agentProjects.IndexOf("REFERENCES `manager_projects` (`jira_project_key`)", StringComparison.Ordinal));

        var db = new RecordingPatcher(succeed: true);
        Assert.True(new AiDatabasePatcher(db).RunPatcher());
        Assert.DoesNotContain(db.Sql.Where(s => s.Contains("CREATE TABLE")), s => s.Contains("`jira_project_key` VARCHAR"));
    }

    private static List<string> Sql()
    {
        var patcher = new RecordingPatcher(succeed: true);
        ProjectKeyPatcher.Run(patcher);
        return patcher.Sql;
    }

    private sealed class RecordingPatcher(bool succeed) : IDBPatcher
    {
        public string System { get; private set; } = "";
        public List<int> PatchIds { get; } = [];
        public List<string> Sql { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;

        public bool Patch(string system, int patchId, string sql)
        {
            if (system == "ProjectKey" || system == "AgentTables" || system == "StartupDatabasePatcher")
            {
                PatchIds.Add(patchId);
            }
            Sql.Add(sql);
            return succeed;
        }

        public bool Successful() => succeed;
    }
}
