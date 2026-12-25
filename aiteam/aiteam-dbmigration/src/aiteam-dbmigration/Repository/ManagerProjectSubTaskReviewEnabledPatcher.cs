using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-756: adds a per-project sub-task review switch (<c>manager_projects.subtask_review_enabled</c>).
/// The flag only applies to sub-task PRs and can only be on when <c>review_enabled</c> is on, which is
/// enforced by the dashboard. No data is backfilled: existing projects end up with FALSE. The patch is idempotent.
/// </summary>
public static class ManagerProjectSubTaskReviewEnabledPatcher
{
    public static bool Run(IDBPatcher patcher)
    {
        const string system = "ManagerProjectSubTaskReviewEnabled";
        patcher.Init(system);

        // Patch() also returns false for an already applied patch, so only Successful() tells whether it failed.
        patcher.Patch(system, 1,
            "ALTER TABLE `manager_projects` ADD COLUMN IF NOT EXISTS `subtask_review_enabled` BOOLEAN NOT NULL DEFAULT FALSE");
        return patcher.Successful();
    }
}
