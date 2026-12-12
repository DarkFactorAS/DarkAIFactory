using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-353: the automatic merge is a per-project setting (<c>manager_projects.auto_merge</c>) instead of the
/// AIAGENT_AUTO_MERGE environment variable. Existing projects default to off. The patch is idempotent.
/// </summary>
public static class ManagerProjectAutoMergePatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ManagerProjectAutoMerge";
        patcher.Init(system);

        patcher.Patch(system, 1,
            """
            ALTER TABLE `manager_projects`
                ADD COLUMN IF NOT EXISTS `auto_merge` BOOLEAN NOT NULL DEFAULT FALSE
            """);
        return patcher.Successful();
    }
}
