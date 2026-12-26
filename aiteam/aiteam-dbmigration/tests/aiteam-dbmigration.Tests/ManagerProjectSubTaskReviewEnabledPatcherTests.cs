using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class ManagerProjectSubTaskReviewEnabledPatcherTests
{
    [Fact]
    public void Patcher_RunsAndUsesSystemName()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ManagerProjectSubTaskReviewEnabledPatcher.Run(patcher));

        Assert.Equal("ManagerProjectSubTaskReviewEnabled", patcher.System);
        Assert.Equal([1], patcher.PatchIds);
    }

    [Fact]
    public void Patcher_AddsColumnDefaultingToOff()
    {
        var patcher = new RecordingPatcher(succeed: true);
        ManagerProjectSubTaskReviewEnabledPatcher.Run(patcher);

        Assert.Contains("ADD COLUMN IF NOT EXISTS `subtask_review_enabled` BOOLEAN NOT NULL DEFAULT FALSE", patcher.Sql[0]);
        Assert.DoesNotContain("UPDATE", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_RunTwiceIsSafe()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ManagerProjectSubTaskReviewEnabledPatcher.Run(patcher));
        Assert.True(ManagerProjectSubTaskReviewEnabledPatcher.Run(patcher));

        Assert.Equal([1, 1], patcher.PatchIds);
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        Assert.False(ManagerProjectSubTaskReviewEnabledPatcher.Run(new RecordingPatcher(succeed: false)));
    }

    [Fact]
    public void Patcher_SucceedsWhenPatchIsAlreadyApplied()
    {
        Assert.True(ManagerProjectSubTaskReviewEnabledPatcher.Run(new AlreadyAppliedPatcher()));
    }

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
