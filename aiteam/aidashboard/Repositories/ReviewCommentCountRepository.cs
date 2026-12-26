using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public interface IReviewCommentCountRepository
{
    /// <summary>Solved/total tracked PR review comments per Jira key. Keys without comments are absent.</summary>
    IReadOnlyDictionary<string, (int Resolved, int Total)> GetCounts(IReadOnlyCollection<string> jiraKeys);

    /// <summary>
    /// Why an open pull request per Jira key is not merged automatically; keys without a reason are absent.
    /// </summary>
    IReadOnlyDictionary<string, string> GetAutoMergeBlocked(IReadOnlyCollection<string> jiraKeys) =>
        new Dictionary<string, string>();
}

public sealed class ReviewCommentCountRepository(IDbConnectionFactory connectionFactory) : IReviewCommentCountRepository
{
    public static string BuildSql(int keyCount) =>
        "SELECT pr.jira_key, SUM(CASE WHEN ra.status = 'Resolved' THEN 1 ELSE 0 END), COUNT(*) " +
        "FROM agent_pull_requests pr JOIN agent_review_attempts ra ON ra.pull_request_id = pr.id " +
        // Rows with a negative id are the review agent's CI fixes (CiFailurePolicy.CiAttemptId), not review comments.
        "WHERE ra.github_comment_id > 0 " +
        $"AND pr.jira_key IN ({string.Join(", ", Enumerable.Range(0, keyCount).Select(i => $"@k{i}"))}) " +
        "GROUP BY pr.jira_key";

    // The newest open pull request with a reason wins when an issue has several.
    public static string BuildAutoMergeBlockedSql(int keyCount) =>
        "SELECT pr.jira_key, pr.auto_merge_blocked FROM agent_pull_requests pr " +
        "WHERE pr.state = 'Open' AND pr.auto_merge_blocked IS NOT NULL " +
        $"AND pr.jira_key IN ({string.Join(", ", Enumerable.Range(0, keyCount).Select(i => $"@k{i}"))}) " +
        "ORDER BY pr.id";

    public IReadOnlyDictionary<string, string> GetAutoMergeBlocked(IReadOnlyCollection<string> jiraKeys)
    {
        var keys = jiraKeys.Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (keys.Count == 0)
        {
            return result;
        }

        using var command = connectionFactory.CreateCommand(BuildAutoMergeBlockedSql(keys.Count));
        for (var index = 0; index < keys.Count; index++)
        {
            command.AddParameter($"@k{index}", keys[index]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }

    public IReadOnlyDictionary<string, (int Resolved, int Total)> GetCounts(IReadOnlyCollection<string> jiraKeys)
    {
        var keys = jiraKeys.Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, (int Resolved, int Total)>(StringComparer.Ordinal);
        if (keys.Count == 0)
        {
            return result;
        }

        using var command = connectionFactory.CreateCommand(BuildSql(keys.Count));
        for (var index = 0; index < keys.Count; index++)
        {
            command.AddParameter($"@k{index}", keys[index]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = (Convert.ToInt32(reader.GetValue(1)), Convert.ToInt32(reader.GetValue(2)));
        }

        return result;
    }
}
