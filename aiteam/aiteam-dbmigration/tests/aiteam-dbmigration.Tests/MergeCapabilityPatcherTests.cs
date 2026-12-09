using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class MergeCapabilityPatcherTests
{
    [Fact]
    public void Patcher_AddsMergeEnumRenamesTheRulesetAndEnablesMergeForReviewAgents()
    {
        var patcher = new RecordingPatcher();

        Assert.True(MergeCapabilityPatcher.Run(patcher));

        Assert.Equal("MergeCapability", patcher.System);
        Assert.Equal([1, 2, 3, 4, 5, 6], patcher.PatchIds);
        foreach (var index in new[] { 0, 1, 2, 3 })
        {
            Assert.Contains("'Review', 'ScrumMaster', 'Merge')", patcher.Sql[index]);
        }

        Assert.Contains("ALTER TABLE `capability_rulesets`", patcher.Sql[3]);
        Assert.Contains("SET `name` = 'Merge.MergeConflict', `capability` = 'Merge'", patcher.Sql[4]);
        Assert.Contains("WHERE `name` = 'Review.MergeConflict'", patcher.Sql[4]);
        Assert.Contains("INSERT IGNORE INTO `agent_capabilities`", patcher.Sql[5]);
        Assert.Contains("SELECT `agent_id`, 'Merge', `enabled`", patcher.Sql[5]);
        Assert.Contains("`capability` = 'Review'", patcher.Sql[5]);
    }

    [Fact]
    public void Patcher_StopsAfterAFailure()
    {
        var patcher = new RecordingPatcher(failingPatch: 2);

        Assert.False(MergeCapabilityPatcher.Run(patcher));

        Assert.Equal([1, 2], patcher.PatchIds);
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
