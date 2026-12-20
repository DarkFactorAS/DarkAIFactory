using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-666: <c>manager_projects.website_url</c> holds the optional URL of the website the project belongs to.
/// Existing projects get NULL. The patch is idempotent (<c>ADD COLUMN IF NOT EXISTS</c>).
/// Rollout: system <c>ManagerProjectWebsite</c>, patch 1; run the migration before deploying
/// the consumers (aiagent and dashboard) that read or write <c>website_url</c>.
/// </summary>
public static class ManagerProjectWebsitePatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ManagerProjectWebsite";
        patcher.Init(system);

        patcher.Patch(system, 1,
            """
            ALTER TABLE `manager_projects`
                ADD COLUMN IF NOT EXISTS `website_url` VARCHAR(512) NULL
            """);
        return patcher.Successful();
    }
}
