using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class DoneTaskWaitingSincePatcherTests
{
    [Fact]
    public void Patcher_clears_only_waiting_since_on_done_tasks()
    {
        var patcher = new RecordingPatcher();

        Assert.True(DoneTaskWaitingSincePatcher.Run(patcher));

        Assert.Equal("DoneTaskWaitingSince", patcher.System);
        Assert.Equal([1], patcher.PatchIds);
        var sql = patcher.Sql[0];
        Assert.Contains("SET t.`waiting_since` = NULL", sql);
        Assert.Contains("`category` = 'Done'", sql);
        Assert.Contains("t.`waiting_since` IS NOT NULL", sql);
        Assert.DoesNotContain("flags", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("labels", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Patcher_reports_failure()
    {
        Assert.False(DoneTaskWaitingSincePatcher.Run(new RecordingPatcher(failingPatch: 1)));
    }

    private sealed class RecordingPatcher(int failingPatch = 0) : IDBPatcher
    {
        private bool _successful = true;
        public string System { get; private set; } = "";
        public List<int> PatchIds { get; } = [];
        public List<string> Sql { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;

        public bool Patch(string system, int patchId, string sql)
        {
            PatchIds.Add(patchId);
            Sql.Add(sql);
            _successful = patchId != failingPatch;
            return _successful;
        }

        public bool Successful() => _successful;
    }
}
