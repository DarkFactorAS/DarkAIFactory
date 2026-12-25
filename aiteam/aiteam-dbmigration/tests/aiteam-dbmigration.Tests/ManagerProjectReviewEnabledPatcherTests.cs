using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class ManagerProjectReviewEnabledPatcherTests
{
    [Fact]
    public void Patcher_AddsColumnDefaultingToOn()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ManagerProjectReviewEnabledPatcher.Run(patcher));

        Assert.Equal("ManagerProjectReviewEnabled", patcher.System);
        Assert.Equal([1, 2], patcher.PatchIds);
        Assert.Contains("ALTER TABLE `manager_projects`", patcher.Sql[0]);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `review_enabled` BOOLEAN NOT NULL DEFAULT TRUE", patcher.Sql[0]);
        Assert.DoesNotContain("DROP", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_OnlyStoredFalseTurnsEveryProjectOff()
    {
        var patcher = new RecordingPatcher(succeed: true);
        ManagerProjectReviewEnabledPatcher.Run(patcher);

        var sql = patcher.Sql[1];
        Assert.Contains("UPDATE `manager_projects` SET `review_enabled` = FALSE", sql);
        Assert.Contains("WHERE EXISTS", sql);
        Assert.Contains("`client` = 'shared' AND `name` = 'GitHub.ReviewEnabled'", sql);
        Assert.Contains("LOWER(TRIM(`value`)) = 'false'", sql);
        // Never sets TRUE: no row or any other value leaves the column default untouched.
        Assert.DoesNotContain("= TRUE", sql);
    }

    [Fact]
    public void Patcher_PreservesGlobalSetting()
    {
        var patcher = new RecordingPatcher(succeed: true);
        ManagerProjectReviewEnabledPatcher.Run(patcher);

        Assert.All(patcher.Sql, sql => Assert.DoesNotContain("DELETE FROM `settings`", sql));
    }

    [Fact]
    public void Patcher_RunTwiceIsRepeatableAndSucceeds()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ManagerProjectReviewEnabledPatcher.Run(patcher));
        Assert.True(ManagerProjectReviewEnabledPatcher.Run(patcher));

        Assert.Equal([1, 2, 1, 2], patcher.PatchIds);
        Assert.Equal(patcher.Sql.Take(2), patcher.Sql.Skip(2));
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        Assert.False(ManagerProjectReviewEnabledPatcher.Run(new RecordingPatcher(succeed: false)));
    }

    [Fact]
    public void Patcher_SucceedsWhenPatchesAreAlreadyApplied()
    {
        Assert.True(ManagerProjectReviewEnabledPatcher.Run(new AlreadyAppliedPatcher()));
    }

    // Same as MySQLDBPatcher: Patch returns false for an already applied patch, while Successful stays true.
    private sealed class AlreadyAppliedPatcher : IDBPatcher
    {
        public bool IsConnected() => true;
        public void Init(string system) { }
        public bool Patch(string system, int patchId, string sql) => false;
        public bool Successful() => true;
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
