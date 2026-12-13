using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-318: registers the flags of the comment modes (Tech discussion) and the manual "Create AI tasks" request as
/// system flags in <c>task_flags</c>. Until now the task store registered them on first use with the key as name, no
/// description and <c>is_system = FALSE</c>, so they could be deleted from the dashboard. Rows that already exist become
/// system flags; a name or description edited in the dashboard is kept. The patch is idempotent.
/// </summary>
public static class TaskModeFlagsPatcher
{
    public const string System = "TaskModeFlags";

    public static readonly TaskTrackerPatcher.SeedFlag[] Flags =
    [
        new("aiagent-tech-discussion", "Tech discussion",
            "A user comment in Tech discussion mode waits for the Tech lead's reply; the task is not handed to the Builder."),
        new("aiagent-create-tasks", "Create AI tasks requested",
            "A human asked the Tech lead to create the AI tasks from the discussion so far.")
    ];

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);

        patcher.Patch(System, 1,
            "INSERT INTO `task_flags` (`flag_key`, `name`, `description`, `is_system`) VALUES\n" +
            string.Join(",\n", Flags.Select(flag =>
                $"    ({Quote(flag.Key)}, {Quote(flag.Name)}, {Quote(flag.Description)}, TRUE)")) +
            """

            ON DUPLICATE KEY UPDATE
                `is_system` = TRUE,
                `name` = IF(`name` = `flag_key` OR `name` = '', VALUES(`name`), `name`),
                `description` = IF(`description` = '', VALUES(`description`), `description`)
            """);
        return patcher.Successful();
    }

    private static string Quote(string value) => CapabilityRulesPatcher.Quote(value);
}
