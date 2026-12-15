using System.Data;
using System.Data.Common;
using AiTeam.Tasks;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

public sealed class TaskWaitingTests
{
    private static readonly DateTime Now = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime Earlier = Now.AddHours(-3);

    [Theory]
    [InlineData(TaskWaiting.ApprovalFlag)]
    [InlineData(TaskWaiting.NeedsCloserLookFlag)]
    [InlineData(TaskWaiting.ReviewStuckFlag)]
    public void LabelTriggersMakeATaskWaiting(string flag) => Assert.True(TaskWaiting.IsWaiting([flag]));

    [Theory]
    [InlineData(TaskWaiting.ApprovalFlag)]
    [InlineData(TaskWaiting.NeedsCloserLookFlag)]
    [InlineData(TaskWaiting.ReviewStuckFlag)]
    [InlineData(SparringFlags.Sparring)]
    public void DoneTaskIsNeverWaiting(string flag)
    {
        Assert.False(TaskWaiting.IsWaiting([flag], TaskWaiting.ApprovalFlag, isDone: true));
        Assert.True(TaskWaiting.IsWaiting([flag], TaskWaiting.ApprovalFlag, isDone: false));
    }

    [Fact]
    public void DoneTaskWithCustomApprovalLabelIsNotWaiting()
    {
        Assert.True(TaskWaiting.IsWaiting(["custom-approval"], "custom-approval", isDone: false));
        Assert.False(TaskWaiting.IsWaiting(["custom-approval"], "custom-approval", isDone: true));
    }

    [Fact]
    public void SparringTaskAwaitingTheUserIsWaiting()
    {
        Assert.True(TaskWaiting.IsWaiting([SparringFlags.Sparring, SparringFlags.Ready]));
        Assert.True(TaskWaiting.IsWaiting([SparringFlags.Sparring]));
        Assert.False(TaskWaiting.IsWaiting([SparringFlags.Sparring, SparringFlags.TechDiscussion]));
        Assert.False(TaskWaiting.IsWaiting([SparringFlags.Sparring, SparringFlags.Approved]));
        Assert.False(TaskWaiting.IsWaiting([SparringFlags.Ready]));
        Assert.False(TaskWaiting.IsWaiting([SparringFlags.Sparring, SparringFlags.Ready, SparringFlags.TechDiscussion]));
        Assert.False(TaskWaiting.IsWaiting([SparringFlags.Sparring, SparringFlags.Ready, SparringFlags.Approved]));
        Assert.False(TaskWaiting.IsWaiting(["other"]));
    }

    [Fact]
    public void SparringWaitingRuleIgnoresReadyForEveryCombination()
    {
        for (var m = 0; m < 16; m++)
        {
            var flags = new List<string>();
            if ((m & 1) != 0) flags.Add(SparringFlags.Sparring);
            if ((m & 2) != 0) flags.Add(SparringFlags.TechDiscussion);
            if ((m & 4) != 0) flags.Add(SparringFlags.Approved);
            if ((m & 8) != 0) flags.Add(SparringFlags.Ready);
            Assert.Equal((m & 1) != 0 && (m & 2) == 0 && (m & 4) == 0, TaskWaiting.IsWaiting(flags));
        }
    }

    [Fact]
    public void NextStampsFirstTransitionKeepsRunningClockAndClearsOnLeaving()
    {
        Assert.Equal(Now, TaskWaiting.Next(false, true, null, Now));
        Assert.Equal(Earlier, TaskWaiting.Next(true, true, Earlier, Now));
        Assert.Null(TaskWaiting.Next(true, true, null, Now));
        Assert.Null(TaskWaiting.Next(true, false, Earlier, Now));
    }

    [Fact]
    public void AddingAWaitingFlagStampsTheTask()
    {
        var db = new FakeTaskDatabase();
        var store = new TaskStore(db);

        Assert.True(store.AddFlag("DFAI-1", TaskWaiting.ApprovalFlag));

        Assert.NotNull(db.WaitingSince);
        Assert.InRange(db.WaitingSince!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public void NeedsCloserLookAndSparringAwaitingUserAlsoStamp()
    {
        var closer = new FakeTaskDatabase();
        new TaskStore(closer).AddFlag("DFAI-1", TaskWaiting.NeedsCloserLookFlag);
        Assert.NotNull(closer.WaitingSince);

        // The AI replied: TechDiscussion is removed and the sparring task starts waiting for the user.
        var sparring = new FakeTaskDatabase(SparringFlags.Sparring, SparringFlags.TechDiscussion);
        var store = new TaskStore(sparring);
        store.RemoveFlag("DFAI-1", SparringFlags.TechDiscussion);
        Assert.NotNull(sparring.WaitingSince);
    }

    [Fact]
    public void NonWaitingFlagDoesNotStamp()
    {
        var db = new FakeTaskDatabase();
        new TaskStore(db).AddFlag("DFAI-1", "other");
        Assert.Null(db.WaitingSince);
    }

    [Fact]
    public void SwitchFromSparringToApprovalKeepsTheTimestamp()
    {
        var db = new FakeTaskDatabase(SparringFlags.Sparring, SparringFlags.Ready) { WaitingSince = Earlier };
        var store = new TaskStore(db);

        store.AddFlag("DFAI-1", TaskWaiting.ApprovalFlag);
        Assert.Equal(Earlier, db.WaitingSince);

        // The plan is approved: sparring no longer waits but approval still does.
        store.AddFlag("DFAI-1", SparringFlags.Approved);
        Assert.Equal(Earlier, db.WaitingSince);
    }

    [Fact]
    public void LeavingTheWaitingStateClearsTheTimestamp()
    {
        var db = new FakeTaskDatabase(TaskWaiting.ApprovalFlag) { WaitingSince = Earlier };
        new TaskStore(db).RemoveFlag("DFAI-1", TaskWaiting.ApprovalFlag);
        Assert.Null(db.WaitingSince);

        var cleared = new FakeTaskDatabase(TaskWaiting.NeedsCloserLookFlag) { WaitingSince = Earlier };
        new TaskStore(cleared).ClearFlags("DFAI-1");
        Assert.Null(cleared.WaitingSince);
    }

    [Fact]
    public void MoveClearsATimestampOfATaskThatIsNotWaiting()
    {
        var db = new FakeTaskDatabase { WaitingSince = Earlier };
        new TaskStore(db).MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Null(db.WaitingSince);

        var waiting = new FakeTaskDatabase(TaskWaiting.ApprovalFlag) { WaitingSince = Earlier };
        new TaskStore(waiting).MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Equal(Earlier, waiting.WaitingSince);
    }

    [Fact]
    public void MoveToDoneClearsWaitingSinceAndKeepsStaleFlags()
    {
        var db = new FakeTaskDatabase(TaskWaiting.ApprovalFlag, TaskWaiting.NeedsCloserLookFlag)
        {
            WaitingSince = Earlier,
            DoneStep = TaskFlowSteps.Selected,
        };
        new TaskStore(db).MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Null(db.WaitingSince);
        Assert.Equal([TaskWaiting.ApprovalFlag, TaskWaiting.NeedsCloserLookFlag], db.Flags);
    }

    [Fact]
    public void MoveToNonDoneStepKeepsWaitingSinceWhileFlagsStillWait()
    {
        var db = new FakeTaskDatabase(TaskWaiting.ApprovalFlag) { WaitingSince = Earlier, DoneStep = "other" };
        new TaskStore(db).MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Equal(Earlier, db.WaitingSince);
    }

    [Fact]
    public void ExistingWaitingRowWithNullStaysNullUntilItReentersWaiting()
    {
        var db = new FakeTaskDatabase(TaskWaiting.ApprovalFlag);
        var store = new TaskStore(db);

        store.AddFlag("DFAI-1", TaskWaiting.NeedsCloserLookFlag);
        store.MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Null(db.WaitingSince);

        store.ClearFlags("DFAI-1");
        store.AddFlag("DFAI-1", TaskWaiting.ApprovalFlag);
        Assert.NotNull(db.WaitingSince);
    }

    [Fact]
    public void ExistingNonReadySparringRowWithNullIsReconciledOnFlagChange()
    {
        var db = new FakeTaskDatabase(SparringFlags.Sparring);
        new TaskStore(db).AddFlag("DFAI-1", "other");
        Assert.NotNull(db.WaitingSince);
    }

    [Fact]
    public void ExistingSparringRowAlreadyWaitingUnderOldRuleKeepsNull()
    {
        var ready = new FakeTaskDatabase(SparringFlags.Sparring, SparringFlags.Ready);
        new TaskStore(ready).AddFlag("DFAI-1", "other");
        Assert.Null(ready.WaitingSince);

        var approval = new FakeTaskDatabase(SparringFlags.Sparring, TaskWaiting.ApprovalFlag);
        new TaskStore(approval).AddFlag("DFAI-1", "other");
        Assert.Null(approval.WaitingSince);
    }

    /// <summary>Emulates the flags and waiting_since of one task by interpreting the SQL TaskStore issues.</summary>
    private sealed class FakeTaskDatabase(params string[] flags) : IDbConnectionFactory
    {
        public List<string> Flags { get; } = [.. flags];
        public DateTime? WaitingSince { get; set; }
        public string? DoneStep { get; set; }
        public string? CurrentStep { get; private set; }

        public IDbConnection CreateConnection() => new FakeConnection(this);

        public IBluDbCommand CreateCommand(string commandText) => new FakeCommand(this, commandText);
        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => new FakeCommand(this, commandText);

        public int Execute(string sql, Dictionary<string, object> parameters)
        {
            if (sql.StartsWith("UPDATE `agent_tasks` t") && parameters.TryGetValue("@step", out var step))
            {
                CurrentStep = (string)step;
                return 1;
            }
            if (sql.Contains("`waiting_since` = NULL"))
            {
                var had = WaitingSince is not null;
                WaitingSince = null;
                return had ? 1 : 0;
            }
            if (sql.Contains("`waiting_since` = @now"))
            {
                if (WaitingSince is not null) return 0;
                WaitingSince = (DateTime)parameters["@now"];
                return 1;
            }
            if (sql.StartsWith("INSERT INTO `agent_task_flags`") || sql.StartsWith("INSERT IGNORE INTO `agent_task_flags`"))
            {
                var flag = (string)parameters["@flag"];
                if (Flags.Contains(flag)) return 0;
                Flags.Add(flag);
                return 1;
            }
            if (sql.StartsWith("DELETE f FROM `agent_task_flags`") || sql.StartsWith("DELETE FROM `agent_task_flags`"))
            {
                var removed = parameters.TryGetValue("@flag", out var flag)
                    ? Flags.RemoveAll(f => f == (string)flag)
                    : Flags.RemoveAll(_ => true);
                return removed;
            }
            return 1;
        }

        public IDataReader Read(string sql)
        {
            var table = new DataTable();
            if (sql.Contains("FROM `task_flow_steps`"))
            {
                foreach (var column in new[] { "step_key", "name", "description", "sort_order", "category", "is_initial", "is_system" })
                    table.Columns.Add(column, typeof(object));
                table.Columns.Add("jira_status", typeof(string));
                table.Columns.Add("auto_advance_to", typeof(string));
                table.Columns.Add("auto_advance_when", typeof(string));
                table.Rows.Add(TaskFlowSteps.Selected, "Selected", "", 1, "ToDo", true, false, DBNull.Value, DBNull.Value, DBNull.Value);
                return table.CreateDataReader();
            }
            table.Columns.Add("flag_key", typeof(string));
            foreach (var flag in Flags) table.Rows.Add(flag);
            return table.CreateDataReader();
        }
    }

    private sealed class FakeConnection(FakeTaskDatabase database) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "test";
        public override string DataSource => "test";
        public override string ServerVersion => "1";
        public override ConnectionState State => _state;
        public override void Open() => _state = ConnectionState.Open;
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new FakeTransaction(this);
        protected override DbCommand CreateDbCommand() => new FakeTransactionCommand(this, database);
    }

    private sealed class FakeTransaction(DbConnection connection) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private sealed class FakeTransactionCommand(DbConnection connection, FakeTaskDatabase database) : DbCommand
    {
        private readonly TaskStoreTransactionTests.TransactionParameterCollection _parameters = new();
        private DbConnection? _connection = connection;
        private DbTransaction? _transaction;

        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get => _connection; set => _connection = value; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get => _transaction; set => _transaction = value; }
        public override void Cancel() { }
        public override void Prepare() { }
        public override object? ExecuteScalar() =>
            CommandText.Contains("FROM `workflow_labels`") ? null
            : CommandText.StartsWith("SELECT s.`category` FROM `agent_tasks`")
                ? (database.DoneStep is not null && database.CurrentStep == database.DoneStep ? "Done" : "ToDo")
            : 1L;
        public override int ExecuteNonQuery() => database.Execute(
            CommandText, _parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value!));
        protected override DbParameter CreateDbParameter() => new TaskStoreTransactionTests.TransactionParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) =>
            (DbDataReader)database.Read(CommandText);
    }

    private sealed class FakeCommand(FakeTaskDatabase database, string commandText) : IBluDbCommand
    {
        private readonly Dictionary<string, object> _parameters = [];

        public bool BindByName { get; set; }
        public int ArrayBindCount { get; set; }
        public string CommandText { get; set; } = commandText;
        public CommandType CommandType { get; set; }
        public IDataParameterCollection Parameters => throw new NotSupportedException();
        public object ExecuteScalar() => 1L;
        public int ExecuteNonQuery() => database.Execute(CommandText, _parameters);
        public IDataReader ExecuteReader() => database.Read(CommandText);
        public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
        public void Prepare() { }
        public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
        public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();

        public IDbDataParameter AddParameter(string name, object value)
        {
            _parameters[name] = value;
            return null!;
        }

        public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction) =>
            AddParameter(name, value);

        public void AddClobParameter(string name, object value) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
