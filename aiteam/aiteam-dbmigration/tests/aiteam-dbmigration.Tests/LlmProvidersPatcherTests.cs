using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class LlmProvidersPatcherTests
{
    [Fact]
    public void Patcher_CreatesProvidersTable()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        Assert.Equal("LlmProviders", patcher.System);
        Assert.Equal([1, 2, 3], patcher.Numbers);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `llm_providers`", patcher.Sql[0]);
        Assert.Contains("`provider` ENUM('Claude', 'Copilot') NOT NULL", patcher.Sql[0]);
        Assert.Contains("`paused` BOOLEAN NOT NULL DEFAULT FALSE", patcher.Sql[0]);
        Assert.Contains("`updated_at`", patcher.Sql[0]);
        Assert.Contains("PRIMARY KEY (`provider`)", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_SeedsUnpausedRowsWithoutOverwriting()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        var sql = patcher.Sql[1];
        Assert.StartsWith("INSERT IGNORE INTO `llm_providers`", sql);
        Assert.Contains("('Claude', FALSE)", sql);
        Assert.Contains("('Copilot', FALSE)", sql);
    }

    [Fact]
    public void Patcher_ConvertsPausedModelsToActive()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        Assert.Equal("UPDATE `llm_models` SET `status` = 'active' WHERE `status` = 'paused'", patcher.Sql[2]);
    }

    [Fact]
    public void Patcher_RunsTwiceWithoutError()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));
        Assert.True(LlmProvidersPatcher.Run(patcher));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Patcher_StopsAtFailingPatch(int failingPatch)
    {
        var patcher = new RecordingPatcher(failingPatch);
        Assert.False(LlmProvidersPatcher.Run(patcher));
        Assert.Equal(failingPatch, patcher.Sql.Count);
    }

    private sealed class RecordingPatcher(int failingPatch) : IDBPatcher
    {
        private bool _successful = true;
        public string System { get; private set; } = "";
        public List<string> Sql { get; } = [];
        public List<int> Numbers { get; } = [];
        public bool IsConnected() => true;
        public void Init(string system) => System = system;
        public bool Patch(string system, int patchId, string sql)
        {
            Sql.Add(sql);
            Numbers.Add(patchId);
            _successful = patchId != failingPatch;
            return _successful;
        }
        public bool Successful() => _successful;
    }
}
