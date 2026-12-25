using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

/// <summary>One agent_pull_requests row of a task. Null merge columns mean the value is not known.</summary>
public sealed record TaskPullRequestRow(
    long PrNumber, string PrUrl, string RepositoryUrl, string State, string? MergeCommitSha, string? MergeBaseRef);

public interface ITaskPullRequestRepository
{
    /// <summary>Pull requests of the task, ordered by PR number.</summary>
    IReadOnlyList<TaskPullRequestRow> ListForTask(string taskKey);
}

public sealed class TaskPullRequestRepository(IDbConnectionFactory connectionFactory) : ITaskPullRequestRepository
{
    public const string Sql =
        "SELECT pr_number, pr_url, repository_url, state, merge_commit_sha, merge_base_ref " +
        "FROM agent_pull_requests WHERE jira_key = @key ORDER BY pr_number, id";

    public IReadOnlyList<TaskPullRequestRow> ListForTask(string taskKey)
    {
        var result = new List<TaskPullRequestRow>();
        using var command = connectionFactory.CreateCommand(Sql);
        command.AddParameter("@key", taskKey);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new TaskPullRequestRow(
                Convert.ToInt64(reader.GetValue(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return result;
    }
}
