using dbmigration.Repository;
using DFCommonLib.DataAccess;

namespace dbmigration.Tests;

public sealed class TaskTemplatesPatcherTests
{
    [Fact]
    public void Patcher_CreatesTaskTemplatesTableIdempotently()
    {
        var patcher = new RecordingPatcher(succeed: true);

        Assert.True(TaskTemplatesPatcher.Run(patcher));

        Assert.Equal("TaskTemplates", patcher.System);
        Assert.Equal([1], patcher.PatchIds);
        Assert.Contains("CREATE TABLE IF NOT EXISTS `task_templates`", patcher.Sql[0]);
        Assert.Contains("UNIQUE KEY `uq_task_templates_name` (`name`)", patcher.Sql[0]);
        Assert.Contains("ENUM('task', 'sparring')", patcher.Sql[0]);
        Assert.Contains("MEDIUMTEXT", patcher.Sql[0]);
        Assert.DoesNotContain("DROP", patcher.Sql[0]);
    }

    [Fact]
    public void Patcher_ReportsFailure()
    {
        Assert.False(TaskTemplatesPatcher.Run(new RecordingPatcher(succeed: false)));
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
