using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Tests;

public sealed class MergeCommitBackfillTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";

    private sealed class Repo(int count) : IAgentPullRequestRepository
    {
        public List<(long After, int Limit)> Asks { get; } = [];
        public Dictionary<long, (string Sha, string? BaseRef)> Stored { get; } = [];
        public void Record(AgentPullRequestRecord pullRequest) { }
        public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) => [];

        public IReadOnlyList<StoredAgentPullRequest> GetMergedWithoutSha(long afterId, int limit)
        {
            Asks.Add((afterId, limit));
            return Enumerable.Range(1, count).Where(i => i > afterId && !Stored.ContainsKey(i)).Take(limit)
                .Select(i => new StoredAgentPullRequest(i,
                    new AgentPullRequestRecord(1, "DFAI-1", "https://github.com/o/r", i, $"https://github.com/o/r/pull/{i}"),
                    PullRequestState.Merged)).ToList();
        }

        public void SetMergeCommit(long id, string sha, string? baseRef) => Stored[id] = (sha, baseRef);
    }

    private sealed class Checker(Func<AgentPullRequestRecord, PullRequestMergeCommit?> answer) : IPullRequestMergeChecker
    {
        public int Calls { get; private set; }
        public Task<bool> IsMergedAsync(string token, AgentPullRequestRecord pr, CancellationToken ct) => Task.FromResult(true);

        public Task<PullRequestMergeCommit?> GetMergeCommitAsync(string token, AgentPullRequestRecord pr, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(answer(pr));
        }
    }

    private static Checker Ok() => new(_ => new PullRequestMergeCommit(Sha, "main"));

    [Fact]
    public async Task RunsInRoundsOfTwentyAndWrapsAround()
    {
        var repo = new Repo(25);
        var backfill = new MergeCommitBackfill(repo, Ok());

        Assert.Equal(20, await backfill.RunAsync("t", default));
        Assert.Equal(5, await backfill.RunAsync("t", default));
        Assert.Equal(0, await backfill.RunAsync("t", default));

        Assert.Equal([(0L, 20), (20L, 20), (0L, 20)], repo.Asks);
        Assert.Equal(25, repo.Stored.Count);
        Assert.Equal((Sha, "main"), repo.Stored[1]);
    }

    [Fact]
    public async Task FailingRowIsLoggedAndOthersAreStored()
    {
        var repo = new Repo(3);
        var checker = new Checker(pr => pr.PullRequestNumber == 2
            ? throw new InvalidOperationException("boom")
            : new PullRequestMergeCommit(Sha, null));

        var stored = await new MergeCommitBackfill(repo, checker).RunAsync("t", default);

        Assert.Equal(2, stored);
        Assert.Equal([1L, 3L], repo.Stored.Keys.Order());
    }

    [Fact]
    public async Task NullResultAndNullShaLeaveRowUnsetAndRetried()
    {
        var repo = new Repo(2);
        var checker = new Checker(pr => pr.PullRequestNumber == 1 ? null : new PullRequestMergeCommit(null, "main"));
        var backfill = new MergeCommitBackfill(repo, checker);

        Assert.Equal(0, await backfill.RunAsync("t", default));
        Assert.Empty(repo.Stored);
        Assert.Equal(0, await backfill.RunAsync("t", default));
        Assert.Equal(4, checker.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task EmptyTokenMakesNoCalls(string? token)
    {
        var repo = new Repo(3);
        var checker = Ok();

        Assert.Equal(0, await new MergeCommitBackfill(repo, checker).RunAsync(token!, default));

        Assert.Empty(repo.Asks);
        Assert.Equal(0, checker.Calls);
    }

    [Fact]
    public async Task CancellationIsRethrown()
    {
        using var cts = new CancellationTokenSource();
        var repo = new Repo(3);
        var checker = new Checker(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new MergeCommitBackfill(repo, checker).RunAsync("t", cts.Token));
        Assert.Equal(1, checker.Calls);
    }
}
