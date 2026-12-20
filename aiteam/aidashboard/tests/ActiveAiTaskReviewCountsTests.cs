using AiDashboard.Agents;
using AiDashboard.Tasks;

namespace AiDashboard.Tests;

public class ActiveAiTaskReviewCountsTests
{
    private sealed class FakeRepo(
        Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, (int, int)>> f,
        Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, string>>? blocked = null)
        : IReviewCommentCountRepository
    {
        public IReadOnlyDictionary<string, (int Resolved, int Total)> GetCounts(IReadOnlyCollection<string> k) =>
            f(k).ToDictionary(p => p.Key, p => (p.Value.Item1, p.Value.Item2));

        public IReadOnlyDictionary<string, string> GetAutoMergeBlocked(IReadOnlyCollection<string> k) =>
            blocked?.Invoke(k) ?? new Dictionary<string, string>();
    }

    private static ActiveAiTask T(string key, string step) => new(key, "s", step, "", []) { StatusKey = step };

    [Fact]
    public void SetsCountsOnlyForInReviewWithTotal()
    {
        var repo = new FakeRepo(_ => new Dictionary<string, (int, int)> { ["A-1"] = (2, 5), ["A-3"] = (0, 0), ["A-2"] = (1, 1) });
        var result = ActiveAiTaskReviewCounts.Enrich(
            [T("A-1", "in review"), T("A-2", "In Progress"), T("A-3", "In Review")], "In Review", repo);
        Assert.Equal((2, 5), (result[0].ReviewResolved, result[0].ReviewTotal));
        Assert.Null(result[1].ReviewTotal);
        Assert.Null(result[2].ReviewTotal);
    }

    [Fact]
    public void ReturnsTasksUnchangedWhenRepositoryThrows()
    {
        var tasks = new[] { T("A-1", "In Review") };
        var result = ActiveAiTaskReviewCounts.Enrich(tasks, "In Review", new FakeRepo(_ => throw new InvalidOperationException("db")));
        Assert.Same(tasks, result);
    }

    [Fact]
    public void SetsAutoMergeBlockedOnlyForInReviewTasks()
    {
        var repo = new FakeRepo(
            _ => new Dictionary<string, (int, int)>(),
            _ => new Dictionary<string, string> { ["A-1"] = "it changes agent code", ["A-2"] = "x" });
        var result = ActiveAiTaskReviewCounts.Enrich([T("A-1", "In Review"), T("A-2", "In Progress")], "In Review", repo);
        Assert.Equal("it changes agent code", result[0].AutoMergeBlocked);
        Assert.Null(result[1].AutoMergeBlocked);
    }

    [Fact]
    public void KeepsCountsWhenAutoMergeStatusFails()
    {
        var repo = new FakeRepo(
            _ => new Dictionary<string, (int, int)> { ["A-1"] = (1, 2) },
            _ => throw new InvalidOperationException("unknown column"));
        var result = ActiveAiTaskReviewCounts.Enrich([T("A-1", "In Review")], "In Review", repo);
        Assert.Equal((1, 2), (result[0].ReviewResolved, result[0].ReviewTotal));
        Assert.Null(result[0].AutoMergeBlocked);
    }

    [Fact]
    public void BuildsParameterizedAutoMergeBlockedQueryForOpenPullRequests()
    {
        var sql = ReviewCommentCountRepository.BuildAutoMergeBlockedSql(2);
        Assert.Contains("IN (@k0, @k1)", sql);
        Assert.Contains("pr.state = 'Open'", sql);
        Assert.Contains("auto_merge_blocked IS NOT NULL", sql);
    }

    [Fact]
    public void BuildsParameterizedInClause()
    {
        var sql = ReviewCommentCountRepository.BuildSql(2);
        Assert.Contains("IN (@k0, @k1)", sql);
        // The review agent's CI fix rows (negative id) are not review comments.
        Assert.Contains("ra.github_comment_id > 0", sql);
    }
}
