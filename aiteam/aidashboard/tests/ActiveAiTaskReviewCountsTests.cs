using AiDashboard.Agents;
using AiDashboard.Tasks;

namespace AiDashboard.Tests;

public class ActiveAiTaskReviewCountsTests
{
    private sealed class FakeRepo(Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, (int, int)>> f)
        : IReviewCommentCountRepository
    {
        public IReadOnlyDictionary<string, (int Resolved, int Total)> GetCounts(IReadOnlyCollection<string> k) =>
            f(k).ToDictionary(p => p.Key, p => (p.Value.Item1, p.Value.Item2));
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
    public void BuildsParameterizedInClause()
    {
        var sql = ReviewCommentCountRepository.BuildSql(2);
        Assert.Contains("IN (@k0, @k1)", sql);
    }
}
