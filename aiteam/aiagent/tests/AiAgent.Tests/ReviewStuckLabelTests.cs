using AiAgent.Capabilities.Review;
using AiAgent.Core;

namespace AiAgent.Tests;

/// <summary>The review-stuck flag on a task whose review comments the agent gave up on, and on its parent task.</summary>
public sealed class ReviewStuckLabelTests
{
    private const string Stuck = "aiagent-review-stuck";
    private static readonly Func<string, bool> NoOpenPullRequests = _ => false;

    private static readonly AgentPullRequestRecord SubTaskPr =
        new(1, "DFAI-517", "https://github.com/o/r", 467, "https://github.com/o/r/pull/467");

    private static ReviewStuckScan FailedScan(int failed = 1) => ReviewStuckScan.Empty.Add(SubTaskPr, failed);

    internal sealed class Tasks : ITaskTracker
    {
        private readonly Dictionary<string, (string? Parent, HashSet<string> Flags)> _tasks =
            new(StringComparer.OrdinalIgnoreCase);

        public List<(string Key, string Text)> Comments { get; } = [];

        public Tasks With(string key, string? parent = null, params string[] flags)
        {
            _tasks[key] = (parent, new HashSet<string>(flags));
            return this;
        }

        public bool Has(string key, string flag) => _tasks[key].Flags.Contains(flag);

        private TrackedIssue Issue(string key) =>
            new(key, "", "") { ParentKey = _tasks[key].Parent, Labels = _tasks[key].Flags.ToArray() };

        public Task<TrackedIssue> GetIssueAsync(string key, CancellationToken ct) => Task.FromResult(Issue(key));

        public Task<IReadOnlyList<TrackedIssue>> SearchAsync(TaskQuery query, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TrackedIssue>>(_tasks.Keys
                .Where(key => query.ProjectKeys.Contains(TaskKeys.ProjectOf(key)))
                .Where(key => query.RequiredFlags.All(flag => _tasks[key].Flags.Contains(flag)))
                .Select(Issue)
                .ToList());

        public Task AddLabelAsync(string key, string label, CancellationToken ct)
        {
            _tasks[key].Flags.Add(label);
            return Task.CompletedTask;
        }

        public Task RemoveLabelAsync(string key, string label, CancellationToken ct)
        {
            _tasks[key].Flags.Remove(label);
            return Task.CompletedTask;
        }

        public Task AddCommentAsync(string key, string text, CancellationToken ct)
        {
            Comments.Add((key, text));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> GetCommentsAsync(string key, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task AddBlockerLabelAsync(string key, string label, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveBlockerLabelAsync(string key, string label, CancellationToken ct) => throw new NotSupportedException();
        public Task TransitionToAsync(string key, string status, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task FailedComment_FlagsSubTaskAndParent_WithOneCommentEach()
    {
        var tasks = new Tasks().With("DFAI-516").With("DFAI-517", parent: "DFAI-516");

        await ReviewCapability.SyncReviewStuckLabelAsync(tasks, "DFAI-517", FailedScan(), NoOpenPullRequests, default);
        await ReviewCapability.SyncReviewStuckLabelAsync(tasks, "DFAI-517", FailedScan(), NoOpenPullRequests, default);

        Assert.True(tasks.Has("DFAI-517", Stuck));
        Assert.True(tasks.Has("DFAI-516", Stuck));
        // Comments only when the flag is newly added, not every cycle.
        Assert.Equal(["DFAI-517", "DFAI-516"], tasks.Comments.Select(c => c.Key));
        Assert.Contains("PR #467 (https://github.com/o/r/pull/467)", tasks.Comments[0].Text);
        Assert.Contains("sub-task DFAI-517", tasks.Comments[1].Text);
    }

    [Fact]
    public async Task NoFailedComments_ClearsSubTaskAndParent()
    {
        var tasks = new Tasks().With("DFAI-516", null, Stuck).With("DFAI-517", "DFAI-516", Stuck);

        await ReviewCapability.SyncReviewStuckLabelAsync(
            tasks, "DFAI-517", ReviewStuckScan.Empty, NoOpenPullRequests, default);

        Assert.False(tasks.Has("DFAI-517", Stuck));
        Assert.False(tasks.Has("DFAI-516", Stuck));
        Assert.Empty(tasks.Comments);
    }

    [Fact]
    public async Task ParentStaysFlagged_WhileAnotherSubTaskIsStuck()
    {
        var tasks = new Tasks()
            .With("DFAI-516", null, Stuck)
            .With("DFAI-517", "DFAI-516", Stuck)
            .With("DFAI-518", "DFAI-516", Stuck);

        await ReviewCapability.SyncReviewStuckLabelAsync(
            tasks, "DFAI-517", ReviewStuckScan.Empty, NoOpenPullRequests, default);

        Assert.False(tasks.Has("DFAI-517", Stuck));
        Assert.True(tasks.Has("DFAI-516", Stuck));
    }

    [Fact]
    public async Task ParentWithOwnOpenPullRequest_IsNotClearedBySubTask()
    {
        var tasks = new Tasks().With("DFAI-516", null, Stuck).With("DFAI-517", "DFAI-516", Stuck);
        var scans = new Dictionary<string, ReviewStuckScan> { ["DFAI-517"] = ReviewStuckScan.Empty };

        await ReviewCapability.SyncReviewStuckLabelAsync(
            tasks, "DFAI-517", ReviewStuckScan.Empty, key => key == "DFAI-516", default, scans);

        Assert.False(tasks.Has("DFAI-517", Stuck));
        Assert.True(tasks.Has("DFAI-516", Stuck));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ParentWithOwnOpenPullRequest_IsReconciledAfterChildClears(bool parentFirst, bool parentStuck)
    {
        var tasks = new Tasks().With("DFAI-516", null, Stuck).With("DFAI-517", "DFAI-516", Stuck);
        var scans = new Dictionary<string, ReviewStuckScan>(StringComparer.OrdinalIgnoreCase)
        {
            ["DFAI-516"] = parentStuck ? FailedScan() : ReviewStuckScan.Empty,
            ["DFAI-517"] = ReviewStuckScan.Empty
        };
        bool HasOpenPullRequest(string key) => scans.ContainsKey(key);
        var keys = parentFirst ? new[] { "DFAI-516", "DFAI-517" } : new[] { "DFAI-517", "DFAI-516" };

        foreach (var key in keys)
        {
            await ReviewCapability.SyncReviewStuckLabelAsync(
                tasks, key, scans[key], HasOpenPullRequest, default, scans);
        }

        Assert.False(tasks.Has("DFAI-517", Stuck));
        Assert.Equal(parentStuck, tasks.Has("DFAI-516", Stuck));
    }

    [Fact]
    public async Task ParentWithOwnOpenPullRequest_StaysFlaggedWhileSiblingIsStuck()
    {
        var tasks = new Tasks()
            .With("DFAI-516", null, Stuck)
            .With("DFAI-517", "DFAI-516", Stuck)
            .With("DFAI-518", "DFAI-516", Stuck);
        var scans = new Dictionary<string, ReviewStuckScan>(StringComparer.OrdinalIgnoreCase)
        {
            ["DFAI-516"] = ReviewStuckScan.Empty,
            ["DFAI-517"] = ReviewStuckScan.Empty
        };

        await ReviewCapability.SyncReviewStuckLabelAsync(
            tasks, "DFAI-517", scans["DFAI-517"], scans.ContainsKey, default, scans);

        Assert.False(tasks.Has("DFAI-517", Stuck));
        Assert.True(tasks.Has("DFAI-516", Stuck));
    }

    [Fact]
    public async Task ChildClearing_ReconcilesScannedAncestors()
    {
        var tasks = new Tasks()
            .With("DFAI-515", null, Stuck)
            .With("DFAI-516", "DFAI-515", Stuck)
            .With("DFAI-517", "DFAI-516", Stuck);
        var scans = new Dictionary<string, ReviewStuckScan>(StringComparer.OrdinalIgnoreCase)
        {
            ["DFAI-515"] = ReviewStuckScan.Empty,
            ["DFAI-516"] = ReviewStuckScan.Empty,
            ["DFAI-517"] = ReviewStuckScan.Empty
        };

        foreach (var key in scans.Keys)
        {
            await ReviewCapability.SyncReviewStuckLabelAsync(
                tasks, key, scans[key], scans.ContainsKey, default, scans);
        }

        Assert.False(tasks.Has("DFAI-515", Stuck));
        Assert.False(tasks.Has("DFAI-516", Stuck));
        Assert.False(tasks.Has("DFAI-517", Stuck));
    }

    [Fact]
    public async Task ParentOwnScan_KeepsFlagWhileASubTaskIsStuck()
    {
        var tasks = new Tasks().With("DFAI-516").With("DFAI-517", "DFAI-516", Stuck);

        await ReviewCapability.SyncReviewStuckLabelAsync(
            tasks, "DFAI-516", ReviewStuckScan.Empty, NoOpenPullRequests, default);

        Assert.True(tasks.Has("DFAI-516", Stuck));
        Assert.Single(tasks.Comments);
        Assert.Contains("a sub-task", tasks.Comments[0].Text);
    }

    [Fact]
    public async Task TaskWithoutParent_OnlyItselfIsFlagged()
    {
        var tasks = new Tasks().With("DFAI-600").With("DFAI-601");

        await ReviewCapability.SyncReviewStuckLabelAsync(tasks, "DFAI-600", FailedScan(2), NoOpenPullRequests, default);

        Assert.True(tasks.Has("DFAI-600", Stuck));
        Assert.False(tasks.Has("DFAI-601", Stuck));
        Assert.Contains("gave up on 2 review comment(s)", tasks.Comments.Single().Text);
    }

    [Fact]
    public void Scan_AddsUpFailedCommentsOverPullRequests()
    {
        var other = SubTaskPr with { PullRequestNumber = 468 };
        var scan = ReviewStuckScan.Empty.Add(SubTaskPr, 1).Add(other, 0).Add(other, 2);

        Assert.Equal(3, scan.FailedComments);
        Assert.Equal([467L, 468L], scan.StuckPullRequests.Select(pr => pr.PullRequestNumber));
    }
}
