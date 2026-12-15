using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class StepEnteredAtPatcherTests
{
    [Fact]
    public void Patcher_adds_nullable_column_and_backfills_from_updated_idempotently()
    {
        var patcher = new RecordingPatcher();

        Assert.True(StepEnteredAtPatcher.Run(patcher));

        Assert.Equal("StepEnteredAt", patcher.System);
        Assert.Equal([1, 2], patcher.PatchIds);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `step_entered_at` DATETIME NULL", patcher.Sql[0]);
        Assert.Contains("SET `step_entered_at` = `updated`", patcher.Sql[1]);
        Assert.Contains("WHERE `step_entered_at` IS NULL", patcher.Sql[1]);
    }

    [Fact]
    public void Patcher_stops_after_a_schema_failure()
    {
        var patcher = new RecordingPatcher(failingPatch: 1);

        Assert.False(StepEnteredAtPatcher.Run(patcher));

        Assert.Equal([1], patcher.PatchIds);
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
