using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// Adds <c>agent_tasks.step_entered_at</c> (when a task entered its current flow step) and backfills existing rows once.
/// Scope: schema and one-time backfill only. The application (task creation in <c>TaskStore.Create</c> and every
/// <c>flow_step</c> transition such as <c>TaskStore.MoveTo</c> and the approval update) must set/reset this column in a
/// coordinated application change; until then new tasks keep it NULL.
/// </summary>
public static class StepEnteredAtPatcher
{
    private const string System = "StepEnteredAt";

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);
        patcher.Patch(System, 1,
            """
            ALTER TABLE `agent_tasks`
                ADD COLUMN IF NOT EXISTS `step_entered_at` DATETIME NULL AFTER `updated`
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        // Existing rows have no step-transition history, so `updated` is the best available estimate.
        patcher.Patch(System, 2,
            """
            UPDATE `agent_tasks`
            SET `step_entered_at` = `updated`
            WHERE `step_entered_at` IS NULL
            """);
        return patcher.Successful();
    }
}
