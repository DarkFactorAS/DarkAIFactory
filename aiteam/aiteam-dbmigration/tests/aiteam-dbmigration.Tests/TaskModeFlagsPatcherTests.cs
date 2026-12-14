using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class TaskModeFlagsPatcherTests
{
    [Fact]
    public void Patcher_RegistersModeFlagsAsSystemFlagsKeepingEdits()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(TaskModeFlagsPatcher.Run(patcher));

        Assert.Equal("TaskModeFlags", patcher.System);
        Assert.Equal([1, 2, 3], patcher.PatchIds);
        var sql = patcher.Sql[0];
        Assert.Contains("INSERT INTO `task_flags` (`flag_key`, `name`, `description`, `is_system`)", sql);
        Assert.Contains("'aiagent-tech-discussion', 'Tech discussion'", sql);
        Assert.Contains("'aiagent-create-tasks', 'Create AI tasks requested'", sql);
        Assert.Contains("ON DUPLICATE KEY UPDATE", sql);
        Assert.Contains("`is_system` = TRUE", sql);
        // Only names that were auto-registered (key as name) or empty are replaced; dashboard edits stay.
        Assert.Contains("IF(`name` = `flag_key` OR `name` = '', VALUES(`name`), `name`)", sql);
        Assert.Contains("IF(`description` = '', VALUES(`description`), `description`)", sql);
        Assert.DoesNotContain("DELETE", sql);

        var sparring = patcher.Sql[1];
        Assert.Contains("'aiagent-sparring', 'Sparring'", sparring);
        Assert.Contains("'aiagent-sparring-ready'", sparring);
        Assert.Contains("'aiagent-sparring-approved'", sparring);
        Assert.Contains("ON DUPLICATE KEY UPDATE", sparring);

        var review = patcher.Sql[2];
        Assert.Contains("'aiagent-review-stuck', 'Review stuck'", review);
        Assert.Contains("ON DUPLICATE KEY UPDATE", review);
    }

    [Fact]
    public void Flags_MatchTheKeysUsedByTheDashboard()
    {
        Assert.Equal(["aiagent-tech-discussion", "aiagent-create-tasks"], TaskModeFlagsPatcher.Flags.Select(flag => flag.Key));
        Assert.Equal(
            ["aiagent-sparring", "aiagent-sparring-ready", "aiagent-sparring-approved"],
            TaskModeFlagsPatcher.SparringFlags.Select(flag => flag.Key));
        Assert.Equal(["aiagent-review-stuck"], TaskModeFlagsPatcher.ReviewFlags.Select(flag => flag.Key));
        Assert.DoesNotContain(
            TaskModeFlagsPatcher.Flags.Concat(TaskModeFlagsPatcher.SparringFlags).Concat(TaskModeFlagsPatcher.ReviewFlags),
            flag => TaskTrackerPatcher.Flags.Any(seeded => seeded.Key == flag.Key));
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        var patcher = new RecordingPatcher(succeed: false);
        Assert.False(TaskModeFlagsPatcher.Run(patcher));
        Assert.Equal([1], patcher.PatchIds);
    }

    private sealed class RecordingPatcher(bool succeed) : IDBPatcher
    {
        public string System { get; private set; } = "";
        public List<int> PatchIds { get; } = [];
        public List<string> Sql { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;

        public bool Patch(string system, int patchId, string sql)
        {
            PatchIds.Add(patchId);
            Sql.Add(sql);
            return succeed;
        }

        public bool Successful() => succeed;
    }
}
