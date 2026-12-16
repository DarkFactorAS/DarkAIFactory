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
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], patcher.Numbers);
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
    public void Patcher_AppliesEightPatches()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        Assert.Equal(8, patcher.Sql.Count);
    }

    [Fact]
    public void Patcher_AddsDisabledColumnIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        var sql = patcher.Sql[2];
        Assert.Equal(3, patcher.Numbers[2]);
        Assert.Contains("ALTER TABLE `llm_providers`", sql);
        Assert.Contains("ADD COLUMN IF NOT EXISTS `disabled` BOOLEAN NOT NULL DEFAULT FALSE", sql);
    }

    [Fact]
    public void Patcher_AddsAutoPauseColumnsIdempotently()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        string[] expected =
        [
            "`auto_paused` BOOLEAN NOT NULL DEFAULT FALSE",
            "`auto_pause_reason` VARCHAR(255) NULL",
            "`auto_paused_at` DATETIME NULL",
            "`auto_pause_resets_at` DATETIME NULL",
            "`auto_pause_suppressed_until` DATETIME NULL",
        ];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(4 + i, patcher.Numbers[3 + i]);
            Assert.Contains("ALTER TABLE `llm_providers` ADD COLUMN IF NOT EXISTS " + expected[i], patcher.Sql[3 + i]);
        }
    }

    [Fact]
    public void Patcher_KeepsPausedColumnAndSeedUnchanged()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        Assert.Contains("`paused` BOOLEAN NOT NULL DEFAULT FALSE", patcher.Sql[0]);
        Assert.DoesNotContain("`disabled`", patcher.Sql[0]);
        Assert.DoesNotContain("`disabled`", patcher.Sql[1]);
        Assert.Contains("('Claude', FALSE)", patcher.Sql[1]);
        Assert.Contains("('Copilot', FALSE)", patcher.Sql[1]);
    }

    [Fact]
    public void Patcher_PreservesModelStatuses()
    {
        var patcher = new RecordingPatcher(0);
        Assert.True(LlmProvidersPatcher.Run(patcher));

        Assert.All(patcher.Sql, sql => Assert.DoesNotContain("llm_models", sql, StringComparison.OrdinalIgnoreCase));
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
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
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
