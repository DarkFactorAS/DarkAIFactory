using System.Collections;
using System.Data;
using System.Data.Common;
using AiTeam.Tasks;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

public sealed class TaskStoreTransactionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SparringChangesUseOneLockedTransaction(bool approve)
    {
        var database = new TransactionDatabase(default, [SparringFlags.Sparring, SparringFlags.Ready]);
        var store = new TaskStore(database);

        if (approve)
            Assert.True(store.ApproveSparringPlan("DFAI-7", "alice", "approved"));
        else
            Assert.NotNull(store.AddSparringComment("DFAI-7", "alice", "question"));

        var connection = Assert.Single(database.Connections);
        Assert.All(connection.Commands, command => Assert.Same(connection.Transaction, command.Transaction));
        Assert.Contains("FOR UPDATE", connection.Commands[0].CommandText);
        Assert.Contains("FOR UPDATE", connection.Commands[1].CommandText);
        Assert.Contains(connection.Commands, command => command.CommandText.Contains("INSERT INTO `agent_task_comments`"));
        Assert.Equal(1, connection.Transaction.CommitCount);
        Assert.Equal(0, database.FactoryCommandCalls);
        // The plan could be approved before and neither state waits afterwards: waiting_since is cleared.
        Assert.Contains(connection.Commands, command => command.CommandText.Contains("`waiting_since` = NULL"));
    }

    [Fact]
    public void SparringApprovalRollsBackWhenDiscussionIsOpen()
    {
        var database = new TransactionDatabase(default, [SparringFlags.Sparring, SparringFlags.Ready, SparringFlags.TechDiscussion]);

        Assert.False(new TaskStore(database).ApproveSparringPlan("DFAI-7", "alice", "approved"));

        var connection = Assert.Single(database.Connections);
        Assert.Equal(2, connection.Commands.Count);
        Assert.Equal(1, connection.Transaction.RollbackCount);
        Assert.Equal(0, connection.Transaction.CommitCount);
    }

    [Fact]
    public void JiraFlagReconciliationUsesCommandsFromItsTransactionConnection()
    {
        var updated = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var database = new TransactionDatabase(updated);
        var task = new WorkTask(
            7, "DFAI-7", "DFAI", "title", "description", TaskFlowSteps.ToDo, TaskIssueTypes.Task,
            null, 0, null, "DFAI-70", "old-hash", updated, updated)
        {
            JiraLabelsSynced = false
        };

        new TaskStore(database).ReconcileJiraFlagsAndSync(task, ["needs-review"], "new-hash");

        var connection = Assert.Single(database.Connections);
        Assert.Equal(6, connection.Commands.Count);
        Assert.All(connection.Commands, command => Assert.Same(connection.Transaction, command.Transaction));
        Assert.Equal(1, connection.Transaction.CommitCount);
        Assert.Equal(0, connection.Transaction.RollbackCount);
        Assert.Equal(0, database.FactoryCommandCalls);
        Assert.Contains("INSERT IGNORE INTO `task_flags`", connection.Commands[1].CommandText);
        Assert.Contains("ON DUPLICATE KEY UPDATE `blocker_managed` = FALSE", connection.Commands[2].CommandText);
        Assert.Contains("FROM `workflow_labels`", connection.Commands[3].CommandText);
        Assert.Contains("UPDATE `agent_tasks`", connection.Commands[^1].CommandText);
    }

    [Fact]
    public void StaleTaskSnapshotRollsBackAfterTheReaderIsDisposed()
    {
        var updated = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var database = new TransactionDatabase(updated);
        var task = new WorkTask(
            7, "DFAI-7", "DFAI", "stale title", "description", TaskFlowSteps.ToDo, TaskIssueTypes.Task,
            null, 0, null, "DFAI-70", "old-hash", updated, updated)
        {
            JiraLabelsSynced = false
        };

        new TaskStore(database).ReconcileJiraFlagsAndSync(task, ["needs-review"], "new-hash");

        var connection = Assert.Single(database.Connections);
        Assert.False(connection.ReaderActive);
        Assert.Equal(1, connection.Transaction.RollbackCount);
        Assert.Equal(0, connection.Transaction.CommitCount);
        Assert.Single(connection.Commands);
    }

    private sealed class TransactionDatabase(DateTime updated, string[]? sparringFlags = null) : IDbConnectionFactory
    {
        public List<TransactionConnection> Connections { get; } = [];
        public int FactoryCommandCalls { get; private set; }

        public IDbConnection CreateConnection()
        {
            var connection = new TransactionConnection(updated, sparringFlags);
            Connections.Add(connection);
            return connection;
        }

        public IBluDbCommand CreateCommand(string commandText)
        {
            FactoryCommandCalls++;
            throw new InvalidOperationException("Reconciliation commands must use their transaction connection.");
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection)
        {
            FactoryCommandCalls++;
            throw new InvalidOperationException("Reconciliation commands must use their transaction connection.");
        }
    }

    private sealed class TransactionConnection(DateTime updated, string[]? sparringFlags) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;

        public List<TransactionCommand> Commands { get; } = [];
        public TransactionDbTransaction Transaction { get; private set; } = null!;
        public bool ReaderActive { get; set; }
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "test";
        public override string DataSource => "test";
        public override string ServerVersion => "1";
        public override ConnectionState State => _state;

        public override void Open() => _state = ConnectionState.Open;
        public override void Close() => _state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            Transaction = new TransactionDbTransaction(this);

        protected override DbCommand CreateDbCommand()
        {
            var command = new TransactionCommand(this, updated, sparringFlags);
            Commands.Add(command);
            return command;
        }
    }

    private sealed class TransactionDbTransaction(DbConnection connection) : DbTransaction
    {
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => connection;
        public override void Commit() => CommitCount++;
        public override void Rollback()
        {
            if (((TransactionConnection)connection).ReaderActive)
            {
                throw new InvalidOperationException("Rollback cannot run while a data reader is active.");
            }

            RollbackCount++;
        }
    }

    private sealed class TransactionCommand(TransactionConnection connection, DateTime updated, string[]? sparringFlags) : DbCommand
    {
        private readonly TransactionParameterCollection _parameters = new();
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
        public override int ExecuteNonQuery() => 1;
        public override object? ExecuteScalar() => sparringFlags is null ? null : 7L;
        protected override DbParameter CreateDbParameter() => new TransactionParameter();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var table = new DataTable();
            if (sparringFlags is not null)
            {
                table.Columns.Add("flag_key", typeof(string));
                foreach (var flag in sparringFlags) table.Rows.Add(flag);
                connection.ReaderActive = true;
                return new TrackingReader(table.CreateDataReader(), connection);
            }
            table.Columns.Add("title", typeof(string));
            table.Columns.Add("description", typeof(string));
            table.Columns.Add("flow_step", typeof(string));
            table.Columns.Add("jira_key", typeof(string));
            table.Columns.Add("jira_synced_hash", typeof(string));
            table.Columns.Add("updated", typeof(DateTime));
            table.Columns.Add("jira_labels_synced", typeof(bool));
            table.Columns.Add("flag_key", typeof(string));
            table.Rows.Add("title", "description", TaskFlowSteps.ToDo, "DFAI-70", "old-hash", updated, false, DBNull.Value);
            connection.ReaderActive = true;
            return new TrackingReader(table.CreateDataReader(), connection);
        }
    }

    private sealed class TrackingReader(DataTableReader reader, TransactionConnection connection) : DbDataReader
    {
        public override int Depth => reader.Depth;
        public override int FieldCount => reader.FieldCount;
        public override bool HasRows => reader.HasRows;
        public override bool IsClosed => reader.IsClosed;
        public override int RecordsAffected => reader.RecordsAffected;
        public override object this[int ordinal] => reader[ordinal];
        public override object this[string name] => reader[name];
        public override bool GetBoolean(int ordinal) => reader.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => reader.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
            reader.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => reader.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
            reader.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => reader.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => reader.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => reader.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => reader.GetDouble(ordinal);
        public override Type GetFieldType(int ordinal) => reader.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => reader.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => reader.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => reader.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => reader.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => reader.GetInt64(ordinal);
        public override string GetName(int ordinal) => reader.GetName(ordinal);
        public override int GetOrdinal(string name) => reader.GetOrdinal(name);
        public override string GetString(int ordinal) => reader.GetString(ordinal);
        public override object GetValue(int ordinal) => reader.GetValue(ordinal);
        public override int GetValues(object[] values) => reader.GetValues(values);
        public override bool IsDBNull(int ordinal) => reader.IsDBNull(ordinal);
        public override bool NextResult() => reader.NextResult();
        public override bool Read() => reader.Read();
        public override IEnumerator GetEnumerator() => ((IEnumerable)reader).GetEnumerator();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                reader.Dispose();
                connection.ReaderActive = false;
            }

            base.Dispose(disposing);
        }
    }

    internal sealed class TransactionParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = string.Empty;
        public override string SourceColumn { get; set; } = string.Empty;
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    internal sealed class TransactionParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => ((ICollection)_items).SyncRoot;
        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (var value in values) Add(value!); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) =>
            _items.FindIndex(parameter => parameter.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value)
        {
            var index = IndexOf(parameterName);
            if (index < 0) _items.Add(value);
            else _items[index] = value;
        }
    }
}
