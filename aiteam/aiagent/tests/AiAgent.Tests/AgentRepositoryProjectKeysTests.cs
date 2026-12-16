using System.Data;
using AiAgent.Repositories;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

public sealed class AgentRepositoryProjectKeysTests
{
    [Fact]
    public void QueryReadsManagerProjectsGuardedByFlagAndUnionsAgentProjects()
    {
        var database = new FakeDatabase();
        new AgentRepository(database).GetProjectKeys(7);

        var command = Assert.Single(database.Commands);
        Assert.Contains("FROM `manager_projects`", command.CommandText);
        Assert.Contains("`all_projects` = TRUE", command.CommandText);
        Assert.Contains("UNION SELECT `project_key` FROM `agent_projects` WHERE `agent_id` = @id", command.CommandText);
        Assert.EndsWith("ORDER BY `project_key`", command.CommandText);
        Assert.Equal(7L, command.Values["@id"]);
    }

    [Fact]
    public void AllProjectsAgentGetsEveryManagerProjectIncludingNewlyAddedProject()
    {
        var database = new FakeDatabase();
        database.ManagerProjects.AddRange(["OTHER", "DFAI", "NEWPROJ"]);
        database.AllProjectsAgents.Add(1);
        database.AgentProjects.Add((1, "DFAI"));
        database.AgentProjects.Add((2, "SECRET"));

        var keys = new AgentRepository(database).GetProjectKeys(1);

        Assert.Equal(["DFAI", "NEWPROJ", "OTHER"], keys);
    }

    [Fact]
    public void AgentWithFlagOffGetsOnlyAgentProjectKeys()
    {
        var database = new FakeDatabase();
        database.ManagerProjects.AddRange(["DFAI", "NEWPROJ", "OTHER"]);
        database.AllProjectsAgents.Add(1);
        database.AgentProjects.Add((2, "DFAI"));
        database.AgentProjects.Add((1, "OTHER"));

        var keys = new AgentRepository(database).GetProjectKeys(2);

        Assert.Equal(["DFAI"], keys);
    }

    /// <summary>
    /// Minimal in-memory stand-in for the project-key query. It evaluates each UNION branch against
    /// source-specific data: the <c>manager_projects</c> branch honours the <c>all_projects</c> guard (only when the
    /// SQL contains it) and the <c>agent_projects</c> branch filters by <c>@id</c>. A query that ignores either
    /// source or the flag therefore yields different rows.
    /// </summary>
    private sealed class FakeDatabase : IDbConnectionFactory
    {
        private const string FlagGuard =
            "EXISTS (SELECT 1 FROM `agent_definitions` WHERE `id` = @id AND `all_projects` = TRUE)";

        public List<Command> Commands { get; } = [];
        public List<string> ManagerProjects { get; } = [];
        public HashSet<long> AllProjectsAgents { get; } = [];
        public List<(long AgentId, string ProjectKey)> AgentProjects { get; } = [];

        public IDbConnection CreateConnection() => throw new NotSupportedException();

        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText, this);
            Commands.Add(command);
            return command;
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        internal sealed class Command(string commandText, FakeDatabase database) : IBluDbCommand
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
                foreach (var row in Evaluate())
                {
                    table.Rows.Add(row);
                }

                return table.CreateDataReader();
            }

            private IEnumerable<string> Evaluate()
            {
                var agentId = Values.TryGetValue("@id", out var id) ? Convert.ToInt64(id) : (long?)null;
                IEnumerable<string> result = [];

                if (CommandText.Contains("FROM `manager_projects`"))
                {
                    var guarded = CommandText.Contains(FlagGuard);
                    if (!guarded || (agentId is { } managerAgent && database.AllProjectsAgents.Contains(managerAgent)))
                    {
                        result = result.Concat(database.ManagerProjects);
                    }
                }

                if (CommandText.Contains("FROM `agent_projects` WHERE `agent_id` = @id") && agentId is { } agent)
                {
                    result = result.Concat(database.AgentProjects.Where(p => p.AgentId == agent).Select(p => p.ProjectKey));
                }

                if (CommandText.Contains("UNION"))
                {
                    result = result.Distinct();
                }

                if (CommandText.Contains("ORDER BY `project_key`"))
                {
                    result = result.OrderBy(k => k, StringComparer.Ordinal);
                }

                return result.ToList();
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
