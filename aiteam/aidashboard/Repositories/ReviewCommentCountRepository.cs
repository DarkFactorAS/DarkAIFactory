using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

public interface IReviewCommentCountRepository
{
    /// <summary>Solved/total tracked PR review comments per Jira key. Keys without comments are absent.</summary>
    IReadOnlyDictionary<string, (int Resolved, int Total)> GetCounts(IReadOnlyCollection<string> jiraKeys);
}

public sealed class ReviewCommentCountRepository(IDbConnectionFactory connectionFactory) : IReviewCommentCountRepository
{
    public static string BuildSql(int keyCount) =>
        "SELECT pr.jira_key, SUM(CASE WHEN ra.status = 'Resolved' THEN 1 ELSE 0 END), COUNT(*) " +
        "FROM agent_pull_requests pr JOIN agent_review_attempts ra ON ra.pull_request_id = pr.id " +
        $"WHERE pr.jira_key IN ({string.Join(", ", Enumerable.Range(0, keyCount).Select(i => $"@k{i}"))}) " +
        "GROUP BY pr.jira_key";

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
