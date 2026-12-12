using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class ManagerProjectAutoMergePatcherTests
{
    [Fact]
    public void Patcher_AddsAutoMergeColumnIdempotentlyDefaultingToOff()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(ManagerProjectAutoMergePatcher.Run(patcher));

        Assert.Equal("ManagerProjectAutoMerge", patcher.System);
        Assert.Equal([1], patcher.PatchIds);
        Assert.Contains("ALTER TABLE `manager_projects`", patcher.Sql[0]);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `auto_merge` BOOLEAN NOT NULL DEFAULT FALSE", patcher.Sql[0]);
        Assert.DoesNotContain("DROP", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        Assert.False(ManagerProjectAutoMergePatcher.Run(new RecordingPatcher(succeed: false)));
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
