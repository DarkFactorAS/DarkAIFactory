using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-596: adds the <c>agent_definitions.all_projects</c> flag. When the flag is on, the agent works on every
/// <c>manager_projects</c> row, including projects added later. Existing agents default to off. The patch is idempotent.
/// </summary>
public static class AgentAllProjectsPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "AgentAllProjects";
        patcher.Init(system);

        patcher.Patch(system, 1,
            """
            ALTER TABLE `agent_definitions`
                ADD COLUMN IF NOT EXISTS `all_projects` BOOLEAN NOT NULL DEFAULT FALSE
            """);
        return patcher.Successful();
    }
}
