using DFCommonLib.DataAccess;

namespace dbmigration.Repository;

/// <summary>
/// DFAI-318: registers the flags of the comment modes (Tech discussion), the manual "Create AI tasks" request and the
/// sparring tasks (and the Review agent's "Review stuck" flag) as system flags in <c>task_flags</c>. Until now the task store registered such flags on first use with
/// the key as name, no description and <c>is_system = FALSE</c>, so they could be deleted from the dashboard. Rows that
/// already exist become system flags; a name or description edited in the dashboard is kept. The patches are idempotent.
/// </summary>
public static class TaskModeFlagsPatcher
{
    public const string System = "TaskModeFlags";

    /// <summary>Patch 1: Tech discussion and Create AI tasks.</summary>
    public static readonly TaskTrackerPatcher.SeedFlag[] Flags =
    [
        new("aiagent-tech-discussion", "Tech discussion",
            "A user comment in Tech discussion mode waits for the Tech lead's reply; the task is not handed to the Builder."),
        new("aiagent-create-tasks", "Create AI tasks requested",
            "A human asked the Tech lead to create the AI tasks from the discussion so far.")
    ];

    /// <summary>Patch 2: sparring tasks.</summary>
    public static readonly TaskTrackerPatcher.SeedFlag[] SparringFlags =
    [
        new("aiagent-sparring", "Sparring",
            "Created in Sparring mode: the Tech lead discusses the technical solution and never triages the task."),
        new("aiagent-sparring-ready", "Sparring: no more questions",
            "The Tech lead has no more questions; the dashboard offers Approve Plan."),
        new("aiagent-sparring-approved", "Sparring: plan approved",
            "A human approved the sparring plan; the Tech lead creates the sub-tasks, which go straight to the Builder.")
    ];

    /// <summary>Patch 3: the Review agent gave up on a review comment and a human must take over.</summary>
    public static readonly TaskTrackerPatcher.SeedFlag[] ReviewFlags =
    [
        new("aiagent-review-stuck", "Review stuck",
            "The Review agent gave up on one or more review comments; fix or resolve them on the pull request. " +
            "Also set on the parent task of a stuck sub-task.")
    ];

    public static bool Run(IDBPatcher patcher)
    {
        patcher.Init(System);
        TaskTrackerPatcher.SeedFlag[][] patches = [Flags, SparringFlags, ReviewFlags];
        for (var i = 0; i < patches.Length; i++)
        {
            patcher.Patch(System, i + 1, SeedSql(patches[i]));
            if (!patcher.Successful())
            {
                return false;
            }
        }

        return true;
    }

    private static string SeedSql(IEnumerable<TaskTrackerPatcher.SeedFlag> flags) =>
        "INSERT INTO `task_flags` (`flag_key`, `name`, `description`, `is_system`) VALUES\n" +
        string.Join(",\n", flags.Select(flag =>
            $"    ({Quote(flag.Key)}, {Quote(flag.Name)}, {Quote(flag.Description)}, TRUE)")) +
        """

        ON DUPLICATE KEY UPDATE
            `is_system` = TRUE,
            `name` = IF(`name` = `flag_key` OR `name` = '', VALUES(`name`), `name`),
            `description` = IF(`description` = '', VALUES(`description`), `description`)
        """;

    private static string Quote(string value) => CapabilityRulesPatcher.Quote(value);
}
