using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>Persists when tasks enter a flow step in the Done category.</summary>
public static class TaskCompletionPatcher
{
    private const string System = "TaskCompletion";

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);
        patcher.Patch(System, 1,
            """
            ALTER TABLE `agent_tasks`
                ADD COLUMN IF NOT EXISTS `completed_at` DATETIME NULL AFTER `updated`,
                ADD KEY IF NOT EXISTS `ix_agent_tasks_completed_at` (`completed_at`)
            """);
        if (!patcher.Successful())
        {
            return false;
        }

        // Existing rows have no step-transition history, so `updated` is the best available completion estimate.
        patcher.Patch(System, 2,
            """
            UPDATE `agent_tasks` t
            JOIN `task_flow_steps` s ON s.`step_key` = t.`flow_step`
            SET t.`completed_at` = t.`updated`
            WHERE s.`category` = 'Done' AND t.`completed_at` IS NULL
            """);
        return patcher.Successful();
    }
}
