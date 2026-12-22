using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-727: the GitHub review switch is a per-project setting (<c>manager_projects.review_enabled</c>) instead of
/// the global setting <c>shared/GitHub.ReviewEnabled</c>. The global value is copied into every project (only a
/// stored 'false', trimmed and ignoring case, turns review off) and the global row is removed. The patch is
/// idempotent and must run after <c>IntegrationSettingsPatcher.RunReviewEnabled</c>, which seeds the row.
/// </summary>
public static class ManagerProjectReviewEnabledPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ManagerProjectReviewEnabled";
        patcher.Init(system);

        if (!patcher.Patch(system, 1,
            """
            ALTER TABLE `manager_projects`
                ADD COLUMN IF NOT EXISTS `review_enabled` BOOLEAN NOT NULL DEFAULT TRUE
            """))
        {
            return false;
        }

        if (!patcher.Patch(system, 2,
            """
            UPDATE `manager_projects` SET `review_enabled` = FALSE
            WHERE EXISTS (
                SELECT 1 FROM `settings`
                WHERE `client` = 'shared' AND `name` = 'GitHub.ReviewEnabled'
                  AND LOWER(TRIM(`value`)) = 'false')
            """))
        {
            return false;
        }

        if (!patcher.Patch(system, 3,
            """
            DELETE FROM `settings` WHERE `client` = 'shared' AND `name` = 'GitHub.ReviewEnabled'
            """))
        {
            return false;
        }

        return patcher.Successful();
    }
}
