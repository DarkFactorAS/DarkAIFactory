using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>One-time cleanup: clears waiting_since on tasks whose current flow step is in the Done category.</summary>
public static class DoneTaskWaitingSincePatcher
{
    private const string System = "DoneTaskWaitingSince";

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);
        // Idempotent: only touches rows that still have waiting_since set; flags and labels are untouched.
        patcher.Patch(System, 1,
            """
            UPDATE `agent_tasks` t
            JOIN `task_flow_steps` s ON s.`step_key` = t.`flow_step`
            SET t.`waiting_since` = NULL
            WHERE s.`category` = 'Done' AND t.`waiting_since` IS NOT NULL
            """);
        return patcher.Successful();
    }
}
