using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>Tracks when a task entered its current flow step (<c>agent_tasks.step_entered_at</c>).</summary>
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
