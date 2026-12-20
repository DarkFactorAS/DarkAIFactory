using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-665: <c>manager_projects.website_url</c> holds the optional URL of the website the project belongs to.
/// Existing projects get NULL. The patch is idempotent.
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
