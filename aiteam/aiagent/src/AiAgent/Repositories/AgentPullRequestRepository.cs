using AiAgent.Core;
using DFCommonLib.DataAccess;

namespace AiAgent.Repositories;

public interface IAgentPullRequestRepository
{
    void Record(AgentPullRequestRecord pullRequest);

    IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId);

    /// <summary>
    /// Every tracked pull request, whichever agent opened it. The Jira capability lives on a single agent but must
    /// close issues for pull requests opened by any agent.
    /// </summary>
    IReadOnlyList<AgentPullRequestRecord> GetAll() =>
        throw new NotSupportedException($"{GetType().Name} does not expose all pull requests.");

    /// <summary>
    /// Returns the agent's pull requests together with their persisted <c>agent_pull_requests.id</c>,
    /// which is required as the <c>pull_request_id</c> foreign key when registering review attempts.
    /// </summary>
    IReadOnlyList<StoredAgentPullRequest> GetStoredForAgent(long agentId) =>
        throw new NotSupportedException($"{GetType().Name} does not expose persisted pull request IDs.");

    /// <summary>
    /// Every tracked pull request, whichever agent opened it, with its persisted ID and state. A reviewer agent handles
    /// pull requests opened by the builder agent(s), so it cannot filter on its own agent ID.
    /// </summary>
    IReadOnlyList<StoredAgentPullRequest> GetAllStored() =>
        throw new NotSupportedException($"{GetType().Name} does not expose persisted pull request IDs.");

    /// <summary>Tracked pull requests whose state is <see cref="PullRequestState.Open"/>; terminal rows are not polled.</summary>
    IReadOnlyList<StoredAgentPullRequest> GetAllOpenStored() =>
        GetAllStored().Where(stored => stored.State == PullRequestState.Open).ToList();

    /// <summary>
    /// Moves a pull request from <see cref="PullRequestState.Open"/> to <paramref name="state"/>. A row that is already
    /// terminal is left unchanged.
    /// </summary>
    void MarkState(long id, PullRequestState state) =>
        throw new NotSupportedException($"{GetType().Name} does not persist pull request states.");

    /// <summary>
    /// Stores why a ready pull request is not merged automatically (null clears it), for the dashboard. The default
    /// does nothing, so repositories that do not persist it keep working.
    /// </summary>
    void SetAutoMergeBlocked(long id, string? reason)
    {
    }

    /// <summary>
    /// Merged rows on github.com without a merge commit, with id greater than <paramref name="afterId"/>, oldest
    /// (lowest id) first, at most <paramref name="limit"/> rows.
    /// </summary>
    IReadOnlyList<StoredAgentPullRequest> GetMergedWithoutSha(long afterId, int limit) =>
        throw new NotSupportedException($"{GetType().Name} does not expose merge commits.");

    /// <summary>
    /// Stores the merge commit and base branch of a merged pull request. A stored SHA is never overwritten. The
    /// default does nothing.
    /// </summary>
    void SetMergeCommit(long id, string sha, string? baseRef)
    {
    }
}

/// <summary>
/// Lifecycle of a tracked pull request. Only <see cref="Open"/> rows are polled on GitHub; <see cref="Merged"/> and
/// <see cref="Closed"/> are terminal.
/// </summary>
public enum PullRequestState
{
    Open,
    Merged,
    Closed
}

/// <summary>A pull request row from agent_pull_requests including its database ID and state.</summary>
public sealed record StoredAgentPullRequest(long Id, AgentPullRequestRecord PullRequest, PullRequestState State = PullRequestState.Open,
    string? AutoMergeBlocked = null);

/// <summary>agent_pull_requests.</summary>
public sealed class AgentPullRequestRepository(IDbConnectionFactory connectionFactory) : IAgentPullRequestRepository
{
    public void Record(AgentPullRequestRecord pullRequest)
    {
        // state defaults to 'Open'. The duplicate-key update touches only pr_number, so a terminal state survives.
        using var command = connectionFactory.CreateCommand(
            "INSERT INTO `agent_pull_requests` (`agent_id`, `jira_key`, `repository_url`, `pr_number`, `pr_url`) " +
            "VALUES (@agent_id, @jira_key, @repository_url, @pr_number, @pr_url) " +
            "ON DUPLICATE KEY UPDATE `pr_number` = VALUES(`pr_number`)");
        command.AddParameter("@agent_id", pullRequest.AgentId);
        command.AddParameter("@jira_key", pullRequest.JiraKey);
        command.AddParameter("@repository_url", pullRequest.RepositoryUrl);
        command.AddParameter("@pr_number", pullRequest.PullRequestNumber);
        command.AddParameter("@pr_url", pullRequest.PullRequestUrl);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) =>
        GetStoredForAgent(agentId).Select(stored => stored.PullRequest).ToList();

    public IReadOnlyList<AgentPullRequestRecord> GetAll() =>
        GetAllStored().Select(stored => stored.PullRequest).ToList();

    private const string SelectColumns =
        "SELECT `id`, `agent_id`, `jira_key`, `repository_url`, `pr_number`, `pr_url`, `state`, `auto_merge_blocked` FROM `agent_pull_requests` ";

    public IReadOnlyList<StoredAgentPullRequest> GetStoredForAgent(long agentId)
    {
        using var command = connectionFactory.CreateCommand(SelectColumns + "WHERE `agent_id` = @agent_id ORDER BY `id`");
        command.AddParameter("@agent_id", agentId);
        return ReadStored(command);
    }

    public IReadOnlyList<StoredAgentPullRequest> GetAllStored()
    {
        using var command = connectionFactory.CreateCommand(SelectColumns + "ORDER BY `id`");
        return ReadStored(command);
    }

    public IReadOnlyList<StoredAgentPullRequest> GetAllOpenStored()
    {
        using var command = connectionFactory.CreateCommand(SelectColumns + "WHERE `state` = 'Open' ORDER BY `id`");
        return ReadStored(command);
    }

    public void MarkState(long id, PullRequestState state)
    {
        if (state == PullRequestState.Open)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "A pull request can only be marked Merged or Closed.");
        }

        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_pull_requests` SET `state` = @state, `state_updated` = CURRENT_TIMESTAMP " +
            "WHERE `id` = @id AND `state` = 'Open'");
        command.AddParameter("@state", state.ToString());
        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
    }

    public const int MaxAutoMergeBlockedLength = 300;

    /// <summary>The form of <paramref name="reason"/> that is stored: cut to <see cref="MaxAutoMergeBlockedLength"/>.</summary>
    public static string? TruncateAutoMergeBlocked(string? reason) =>
        reason is { Length: > MaxAutoMergeBlockedLength }
            ? reason[..(MaxAutoMergeBlockedLength - 3)] + "..."
            : reason;

    public void SetAutoMergeBlocked(long id, string? reason)
    {
        reason = TruncateAutoMergeBlocked(reason);

        using var command = connectionFactory.CreateCommand(reason is null
            ? "UPDATE `agent_pull_requests` SET `auto_merge_blocked` = NULL WHERE `id` = @id"
            : "UPDATE `agent_pull_requests` SET `auto_merge_blocked` = @reason WHERE `id` = @id");
        if (reason is not null)
        {
            command.AddParameter("@reason", reason);
        }

        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
    }

    public const int MaxMergeBaseRefLength = 255;

    public IReadOnlyList<StoredAgentPullRequest> GetMergedWithoutSha(long afterId, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        using var command = connectionFactory.CreateCommand(
            SelectColumns + "WHERE `state` = 'Merged' AND `merge_commit_sha` IS NULL " +
            "AND `repository_url` LIKE 'https://github.com/%' AND `id` > @after_id ORDER BY `id` LIMIT @limit");
        command.AddParameter("@after_id", afterId);
        command.AddParameter("@limit", limit);
        return ReadStored(command);
    }

    public void SetMergeCommit(long id, string sha, string? baseRef)
    {
        if (sha is not { Length: 40 } || !sha.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException("The merge commit SHA must be 40 hexadecimal characters.", nameof(sha));
        }

        if (baseRef is { Length: > MaxMergeBaseRefLength })
        {
            baseRef = baseRef[..MaxMergeBaseRefLength];
        }

        using var command = connectionFactory.CreateCommand(baseRef is null
            ? "UPDATE `agent_pull_requests` SET `merge_commit_sha` = @sha, `merge_base_ref` = NULL " +
              "WHERE `id` = @id AND `merge_commit_sha` IS NULL"
            : "UPDATE `agent_pull_requests` SET `merge_commit_sha` = @sha, `merge_base_ref` = @base_ref " +
              "WHERE `id` = @id AND `merge_commit_sha` IS NULL");
        command.AddParameter("@sha", sha.ToLowerInvariant());
        if (baseRef is not null)
        {
            command.AddParameter("@base_ref", baseRef);
        }

        command.AddParameter("@id", id);
        command.ExecuteNonQuery();
    }

    private static List<StoredAgentPullRequest> ReadStored(IBluDbCommand command)
    {
        using var reader = command.ExecuteReader();
        var result = new List<StoredAgentPullRequest>();
        while (reader.Read())
        {
            result.Add(new StoredAgentPullRequest(
                reader.GetInt64(0),
                new AgentPullRequestRecord(
                    reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4), reader.GetString(5)),
                Enum.Parse<PullRequestState>(reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return result;
    }
}
