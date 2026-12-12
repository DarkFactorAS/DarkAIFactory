using AiAgent.Capabilities.Merge;
using AiAgent.Capabilities.Review;
using AiAgent.Core;
using AiAgent.Repositories;
using AiAgent.Runner;

namespace AiAgent.Tests;

public sealed class MergeCapabilityTests
{
    private sealed class Tracker(params string[] issueKeys) : ITaskTracker
    {
        public List<string> Added { get; } = [];
        public List<string> Removed { get; } = [];
        public List<string> Comments { get; } = [];
        public int Searches { get; private set; }
        public TaskQuery? LastQuery { get; private set; }

        public Task<IReadOnlyList<TrackedIssue>> SearchAsync(TaskQuery query, CancellationToken ct)
        {
            Searches++;
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<TrackedIssue>>(issueKeys.Select(key => new TrackedIssue(key, "", "")).ToList());
        }
        public Task<TrackedIssue> GetIssueAsync(string key, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> GetCommentsAsync(string key, CancellationToken ct) => throw new NotImplementedException();
        public Task AddLabelAsync(string key, string label, CancellationToken ct) { Added.Add(label); return Task.CompletedTask; }
        public Task RemoveLabelAsync(string key, string label, CancellationToken ct) { Removed.Add(label); return Task.CompletedTask; }
        public Task AddBlockerLabelAsync(string key, string label, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveBlockerLabelAsync(string key, string label, CancellationToken ct) => throw new NotSupportedException();
        public Task AddCommentAsync(string key, string text, CancellationToken ct) { Comments.Add(text); return Task.CompletedTask; }
        public Task TransitionToAsync(string key, string status, CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class Rows(params StoredAgentPullRequest[] rows) : IAgentPullRequestRepository
    {
        public void Record(AgentPullRequestRecord pullRequest) { }
        public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) => rows.Select(row => row.PullRequest).ToList();
        public IReadOnlyList<StoredAgentPullRequest> GetStoredForAgent(long agentId) => rows;
        public IReadOnlyList<StoredAgentPullRequest> GetAllStored() => rows;
        public void MarkState(long id, PullRequestState state) { }
    }

    private sealed class NoStore : IReviewAttemptStore
    {
        public IReadOnlyDictionary<long, string> GetHandledComments(long pullRequestId, int maxAttempts) =>
            new Dictionary<long, string>();
        public IReadOnlyDictionary<long, int> GetAttempts(long pullRequestId, IReadOnlyCollection<long> commentIds) =>
            new Dictionary<long, int>();
        public void Record(
            long agentId, long pullRequestId, IReadOnlyCollection<long> commentIds, string status, bool countAttempt,
            string? error) { }
    }

    private sealed class Lock : IAgentClaimLock
    {
        public IDisposable? TryAcquire(long agentId, string issueKey) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private static StoredAgentPullRequest Row(string key, PullRequestState state) =>
        new(1, new AgentPullRequestRecord(1, key, "https://github.com/o/r", 7, "https://github.com/o/r/pull/7"), state);

    private static MergeCapability Create(Tracker? tracker, params StoredAgentPullRequest[] rows) =>
        new(new ReviewOptions("t", "reviewer"), new Rows(rows), new NoStore(), null!,
            new RunnerClient(new Uri("http://runner.invalid")), createTaskTracker: tracker is null ? null : () => tracker);

    private static AgentContext Context() =>
        new(new AgentDefinition(1, "a", "r", "b", "Claude", null, true, false), ["DFAI"], new Lock());

    [Fact]
    public void KindIsMerge() => Assert.Equal(AgentCapabilityKind.Merge, Create(null).Kind);

    [Fact]
    public async Task WithoutATaskTrackerNothingHappens() =>
        await Create(null).RunCycleAsync(Context(), CancellationToken.None);

    [Fact]
    public async Task SearchesForTheMergeRequestedLabel()
    {
        var tracker = new Tracker();
        await Create(tracker).RunCycleAsync(Context(), CancellationToken.None);

        Assert.Equal(1, tracker.Searches);
        Assert.Equal(["aiagent-merge-requested"], tracker.LastQuery!.RequiredFlags);
    }

    [Fact]
    public async Task IssueWhoseRowsAreAllMergedHasTheRequestLabelRemoved()
    {
        var tracker = new Tracker("DFAI-1");
        await Create(tracker, Row("DFAI-1", PullRequestState.Merged)).RunCycleAsync(Context(), CancellationToken.None);

        Assert.Equal(["aiagent-merge-requested"], tracker.Removed);
        Assert.Empty(tracker.Added);
    }

    [Fact]
    public async Task ClosedPullRequestFailsTheRequestWithLabelAndComment()
    {
        var tracker = new Tracker("DFAI-1");
        await Create(tracker, Row("DFAI-1", PullRequestState.Closed)).RunCycleAsync(Context(), CancellationToken.None);

        Assert.Equal(["aiagent-failed"], tracker.Added);
        Assert.Equal(["aiagent-merge-requested"], tracker.Removed);
        Assert.Contains("closed without being merged", Assert.Single(tracker.Comments));
    }

    [Fact]
    public async Task IssueWithoutPullRequestsFailsTheRequest()
    {
        var tracker = new Tracker("DFAI-9");
        await Create(tracker).RunCycleAsync(Context(), CancellationToken.None);

        Assert.Equal(["aiagent-failed"], tracker.Added);
        Assert.Contains("no open pull request", Assert.Single(tracker.Comments));
    }
}
