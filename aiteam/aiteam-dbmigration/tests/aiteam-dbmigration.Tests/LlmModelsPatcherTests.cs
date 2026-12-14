using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class LlmModelsPatcherTests
{
    [Fact]
    public void Patcher_CreatesTableLinkedToProvider()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmModelsPatcher.Run(patcher));

        Assert.Equal("LlmModels", patcher.System);
        Assert.Equal([1, 2, 3, 4], patcher.Numbers);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `llm_models`", patcher.Sql[0]);
        Assert.Contains("`llm_provider` ENUM('Claude', 'Copilot') NOT NULL", patcher.Sql[0]);
        Assert.Contains("UNIQUE KEY `uq_llm_models_provider_model` (`llm_provider`, `model`)", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_SeedsOneDefaultPerProviderWithoutOverwriting()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmModelsPatcher.Run(patcher));

        var sql = patcher.Sql[1];
        Assert.StartsWith("INSERT IGNORE INTO `llm_models`", sql);
        Assert.Contains("('Claude', 'Default (Sonnet 5.5)', 'claude-sonnet-5-5', TRUE, 0)", sql);
        Assert.Contains("('Copilot', 'Default', '', TRUE, 0)", sql);
        Assert.DoesNotContain("gpt-5-mini", sql);
    }

    [Fact]
    public void Patcher_AddsStatusColumnIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmModelsPatcher.Run(patcher));

        var sql = patcher.Sql[2];
        Assert.Contains("ALTER TABLE `llm_models`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `status` ENUM('active', 'inactive', 'paused') NOT NULL DEFAULT 'active'", sql);
    }

    [Fact]
    public void Patcher_SeedsRowsAsActive()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmModelsPatcher.Run(patcher));

        var sql = patcher.Sql[3];
        Assert.StartsWith("INSERT IGNORE INTO `llm_models`", sql);
        Assert.Contains("`sort_order`, `status`)", sql);
        Assert.Contains("('Claude', 'Default (Sonnet 5.5)', 'claude-sonnet-5-5', TRUE, 0, 'active')", sql);
        Assert.Contains("('Copilot', 'Default', '', TRUE, 0, 'active')", sql);
        Assert.DoesNotContain("'inactive')", sql);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Patcher_StopsAtFailingPatch(int failingPatch)
    {
        var patcher = new RecordingPatcher(failingPatch);
        Assert.False(LlmModelsPatcher.Run(patcher));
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
