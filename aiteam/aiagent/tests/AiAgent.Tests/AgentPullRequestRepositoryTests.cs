using System.Data;
using AiAgent.Repositories;
using DFCommonLib.DataAccess;

namespace AiAgent.Tests;

public sealed class AgentPullRequestRepositoryTests
{
    private const string Sha = "ABCDEF0123456789abcdef0123456789ABCDEF01";

    [Fact]
    public void GetMergedWithoutShaFiltersOrdersAndLimits()
    {
        var database = new CommandCapture();
        var result = new AgentPullRequestRepository(database).GetMergedWithoutSha(5, 20);

        Assert.Empty(result);
        var command = Assert.Single(database.Commands);
        Assert.EndsWith(
            "WHERE `state` = 'Merged' AND `merge_commit_sha` IS NULL AND `repository_url` LIKE 'https://github.com/%' " +
            "AND `id` > @after_id ORDER BY `id` LIMIT @limit", command.CommandText);
        Assert.Equal(5L, command.Values["@after_id"]);
        Assert.Equal(20, command.Values["@limit"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GetMergedWithoutShaRejectsNonPositiveLimit(int limit)
    {
        var repository = new AgentPullRequestRepository(new CommandCapture());
        Assert.Throws<ArgumentOutOfRangeException>(() => repository.GetMergedWithoutSha(0, limit));
    }

    [Fact]
    public void SetMergeCommitStoresLowerCaseShaAndBaseRef()
    {
        var database = new CommandCapture();
        new AgentPullRequestRepository(database).SetMergeCommit(7, Sha, "main");

        var command = Assert.Single(database.Commands);
        Assert.Equal(
            "UPDATE `agent_pull_requests` SET `merge_commit_sha` = @sha, `merge_base_ref` = @base_ref " +
            "WHERE `id` = @id AND `merge_commit_sha` IS NULL", command.CommandText);
        Assert.Equal(Sha.ToLowerInvariant(), command.Values["@sha"]);
        Assert.Equal("main", command.Values["@base_ref"]);
        Assert.Equal(7L, command.Values["@id"]);
    }

    [Fact]
    public void SetMergeCommitCutsLongBaseRef()
    {
        var database = new CommandCapture();
        new AgentPullRequestRepository(database).SetMergeCommit(7, Sha, new string('a', 300));

        Assert.Equal(new string('a', 255), Assert.Single(database.Commands).Values["@base_ref"]);
    }

    [Fact]
    public void SetMergeCommitStoresNullBaseRefAsNull()
    {
        var database = new CommandCapture();
        new AgentPullRequestRepository(database).SetMergeCommit(7, Sha, null);

        var command = Assert.Single(database.Commands);
        Assert.Equal(
            "UPDATE `agent_pull_requests` SET `merge_commit_sha` = @sha, `merge_base_ref` = NULL " +
            "WHERE `id` = @id AND `merge_commit_sha` IS NULL", command.CommandText);
        Assert.False(command.Values.ContainsKey("@base_ref"));
        Assert.Equal(7L, command.Values["@id"]);
    }

    [Theory]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("abcdef0123456789abcdef0123456789abcdef012")]
    [InlineData("gbcdef0123456789abcdef0123456789abcdef01")]
    [InlineData("")]
    public void SetMergeCommitRejectsInvalidSha(string sha)
    {
        var database = new CommandCapture();
        Assert.Throws<ArgumentException>(() => new AgentPullRequestRepository(database).SetMergeCommit(7, sha, "main"));
        Assert.Empty(database.Commands);
    }

    private sealed class CommandCapture : IDbConnectionFactory
    {
        public List<Command> Commands { get; } = [];

        public IDbConnection CreateConnection() => throw new NotSupportedException();

        public IBluDbCommand CreateCommand(string commandText)
        {
            var command = new Command(commandText);
            Commands.Add(command);
            return command;
        }

        public IBluDbCommand CreateCommand(string commandText, IDbConnection connection) => CreateCommand(commandText);

        internal sealed class Command(string commandText) : IBluDbCommand
        {
            public Dictionary<string, object> Values { get; } = [];
            public bool BindByName { get; set; }
            public int ArrayBindCount { get; set; }
            public string CommandText { get; set; } = commandText;
            public CommandType CommandType { get; set; }
            public IDataParameterCollection Parameters => throw new NotSupportedException();
            public int ExecuteNonQuery() => 1;
            public IDataReader ExecuteReader() => new DataTable().CreateDataReader();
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
