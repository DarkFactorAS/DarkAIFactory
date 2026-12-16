using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class AgentAllProjectsPatcherTests
{
    [Fact]
    public void Patcher_AddsAllProjectsColumnIdempotentlyDefaultingToOff()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(AgentAllProjectsPatcher.Run(patcher));

        Assert.Equal("AgentAllProjects", patcher.System);
        Assert.Equal([1], patcher.PatchIds);
        Assert.Contains("ALTER TABLE `agent_definitions`", patcher.Sql[0]);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `all_projects` BOOLEAN NOT NULL DEFAULT FALSE", patcher.Sql[0]);
        Assert.DoesNotContain("DROP", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        Assert.False(AgentAllProjectsPatcher.Run(new RecordingPatcher(succeed: false)));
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
