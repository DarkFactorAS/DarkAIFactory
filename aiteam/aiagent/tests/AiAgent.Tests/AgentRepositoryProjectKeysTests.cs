using System.Data;
using AiAgent.Repositories;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

public sealed class AgentRepositoryProjectKeysTests
{
    [Fact]
    public void QueryReadsManagerProjectsGuardedByFlagAndUnionsAgentProjects()
    {
        var database = new FakeDatabase("A", "B");
        new AgentRepository(database).GetProjectKeys(7);

        var command = Assert.Single(database.Commands);
        Assert.Contains("FROM `manager_projects`", command.CommandText);
        Assert.Contains("`all_projects` = TRUE", command.CommandText);
        Assert.Contains("UNION SELECT `project_key` FROM `agent_projects` WHERE `agent_id` = @id", command.CommandText);
        Assert.EndsWith("ORDER BY `project_key`", command.CommandText);
        Assert.Equal(7L, command.Values["@id"]);
    }

    [Fact]
    public void AllProjectsAgentGetsEveryRowIncludingNewlyAddedProject()
    {
        var database = new FakeDatabase("DFAI", "NEWPROJ", "OTHER");
        var keys = new AgentRepository(database).GetProjectKeys(1);

        Assert.Equal(["DFAI", "NEWPROJ", "OTHER"], keys);
    }

    [Fact]
    public void AgentWithFlagOffGetsOnlyAgentProjectKeys()
    {
        var database = new FakeDatabase("DFAI");
        var keys = new AgentRepository(database).GetProjectKeys(2);

        Assert.Equal(["DFAI"], keys);
        Assert.Contains("`agent_projects`", Assert.Single(database.Commands).CommandText);
    }

    private sealed class FakeDatabase(params string[] rows) : IDbConnectionFactory
    {
        public List<Command> Commands { get; } = [];

        public IDbConnection CreateConnection() => throw new NotSupportedException();

        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText, rows);
            Commands.Add(command);
            return command;
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        internal sealed class Command(string commandText, string[] rows) : IBluDbCommand
        {
            public Dictionary<string, object> Values { get; } = [];
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public IDataParameterCollection Parameters => throw new NotSupportedException();
            public int ExecuteNonQuery() => 1;

            public IDataReader ExecuteReader()
            {
                var table = new DataTable();
                table.Columns.Add("project_key", typeof(string));
                foreach (var row in rows)
                {
                    table.Rows.Add(row);
                }

                return table.CreateDataReader();
            }

            public object ExecuteScalar() => throw new NotSupportedException();
            public TReturnType ExecuteScalar<TReturnType>() => throw new NotSupportedException();
            public void Prepare() => throw new NotSupportedException();
            public IDbDataParameter AddParameter(string name, DbType dbType) => throw new NotSupportedException();
            public IDbDataParameter AddParameter(IDbDataParameter parameter) => throw new NotSupportedException();

            public IDbDataParameter AddParameter(string name, object value)
            {
                Values[name] = value;
                return null!;
            }

            public IDbDataParameter AddParameter(string name, object value, DbType dbType, ParameterDirection direction) =>
                throw new NotSupportedException();

            public void AddClobParameter(string name, object value) => throw new NotSupportedException();
            public void Dispose() { }
        }
    }
}
