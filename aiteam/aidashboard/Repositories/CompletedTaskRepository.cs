using DFCommonLib.DataAccess;

namespace AiDashboard.Agents;

/// <summary>
/// Usage of every agent_runs row of one Jira issue, across all capabilities. Null means N/A
/// (no run of the issue reported the value); a partial value is the sum of the runs that reported it.
/// </summary>
public sealed record IssueRunTotals(
    string IssueKey, decimal? CostUsd, long? LlmDurationMs, double? WallClockMs, IReadOnlyList<string> AgentNames);

public interface ICompletedTaskRepository
{
    /// <summary>Totals for the given keys. Keys without any run are absent from the result.</summary>
    IReadOnlyList<IssueRunTotals> ListIssueTotals(IReadOnlyCollection<string> issueKeys);
}

public sealed class CompletedTaskRepository(IDbConnectionFactory connectionFactory) : ICompletedTaskRepository
{
    private const string WallClockMs =
        "GREATEST(0, TIMESTAMPDIFF(MICROSECOND, r.started_at, r.finished_at)) / 1000.0";

    // Soft-deleted agents are kept on purpose: they still touched the task.
    public IReadOnlyList<IssueRunTotals> ListIssueTotals(IReadOnlyCollection<string> issueKeys)
    {
        var keys = issueKeys.Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var placeholders = string.Join(", ", keys.Select((_, index) => $"@key{index}"));
        var namesByKey = ReadAgentNames(keys, placeholders);

        var sql =
            "SELECT r.issue_key, SUM(r.cost_usd), SUM(r.llm_duration_ms), " +
            $"SUM(CASE WHEN r.finished_at IS NOT NULL THEN {WallClockMs} END) " +
            "FROM agent_runs r JOIN agent_definitions a ON a.id = r.agent_id " +
            $"WHERE r.issue_key IN ({placeholders}) GROUP BY r.issue_key";

        var result = new List<IssueRunTotals>();
        using var command = connectionFactory.CreateCommand(sql);
        for (var index = 0; index < keys.Count; index++)
        {
            command.AddParameter($"@key{index}", keys[index]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var issueKey = reader.GetString(0);
            if (!namesByKey.TryGetValue(issueKey, out var agentNames))
            {
                agentNames = [];
            }

            result.Add(new IssueRunTotals(
                issueKey,
                ReadDecimal(reader, 1),
                ReadLong(reader, 2),
                ReadDouble(reader, 3),
                agentNames));
        }

        return result;
    }

    // One row per (issue, agent) instead of GROUP_CONCAT, which MySQL truncates at group_concat_max_len.
    private Dictionary<string, IReadOnlyList<string>> ReadAgentNames(List<string> keys, string placeholders)
    {
        var sql =
            "SELECT DISTINCT r.issue_key, a.id, a.name " +
            "FROM agent_runs r JOIN agent_definitions a ON a.id = r.agent_id " +
            $"WHERE r.issue_key IN ({placeholders})";

        var names = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        using var command = connectionFactory.CreateCommand(sql);
        for (var index = 0; index < keys.Count; index++)
        {
            command.AddParameter($"@key{index}", keys[index]);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(2))
            {
                continue;
            }

            var issueKey = reader.GetString(0);
            if (!names.TryGetValue(issueKey, out var set))
            {
                set = new SortedSet<string>(StringComparer.Ordinal);
                names[issueKey] = set;
            }

            set.Add(reader.GetString(2));
        }

        return names.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.ToList(),
            StringComparer.Ordinal);
    }

    private static decimal? ReadDecimal(System.Data.IDataRecord reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToDecimal(reader.GetValue(index));

    private static long? ReadLong(System.Data.IDataRecord reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToInt64(reader.GetValue(index));

    private static double? ReadDouble(System.Data.IDataRecord reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToDouble(reader.GetValue(index));
}
