using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Tests;

public sealed class ScrumMasterCapabilityTests
{
    private static AgentContext Context(params string[] projects) =>
        new(new AgentDefinition(1, "a", "r", "b", "Claude", null, true, false), projects, new AlwaysLock());

    private static ScrumMasterConfig Config(InMemoryTaskStore store) =>
        new(store.GetSteps(), "token", "aiagent-ignored", "aiagent-failed");

    private static ScrumMasterCapability Capability(
        InMemoryTaskStore store, FakePullRequests prs, params string[] merged) =>
        new(() => Config(store), new DbTaskTracker(store), prs, new FakeMerge([.. merged]),
            _ => new Uri("https://github.com/o/r"));

    private sealed class BackfillRepo(bool failProjectSteps) : IAgentPullRequestRepository
    {
        public int BackfillAsks { get; private set; }
        public void Record(AgentPullRequestRecord pullRequest) { }
        public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) =>
            failProjectSteps ? throw new InvalidOperationException("project step failed") : [];
        public IReadOnlyList<AgentPullRequestRecord> GetAll() =>
            failProjectSteps ? throw new InvalidOperationException("project step failed") : [];
        public IReadOnlyList<StoredAgentPullRequest> GetAllStored() =>
            failProjectSteps ? throw new InvalidOperationException("project step failed") : [];
        public IReadOnlyList<StoredAgentPullRequest> GetMergedWithoutSha(long afterId, int limit)
        {
            BackfillAsks++;
            throw new InvalidOperationException("backfill failed");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunsMergeCommitBackfillOncePerCycleEvenWhenStepsThrow(bool failProjectSteps)
    {
        var store = new InMemoryTaskStore();
        var prs = new BackfillRepo(failProjectSteps);
        var capability = new ScrumMasterCapability(() => Config(store), new DbTaskTracker(store), prs,
            new FakeMerge([]), _ => new Uri("https://github.com/o/r"));

        await capability.RunCycleAsync(Context("DFAI", "OTHER"), default);

        Assert.Equal(1, prs.BackfillAsks);
    }

    [Fact]
    public async Task ClosesInReviewTaskOnlyWhenAllPullRequestsMerged()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        store.Add("DFAI-2", TaskFlowSteps.InReview);
        store.Add("DFAI-3", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 2, "u2"));
        prs.Records.Add(new(1, "DFAI-2", "https://github.com/o/r", 3, "u3"));
        prs.Records.Add(new(1, "DFAI-2", "https://github.com/o/r", 4, "u4"));

        await Capability(store, prs, "u1", "u2", "u3").RunCycleAsync(Context("DFAI"), default);

        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
    }

    [Fact]
    public async Task ClosesTasksWhosePullRequestsWereOpenedByOtherAgents()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        store.Add("DFAI-2", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(2, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(2, "DFAI-2", "https://github.com/o/r", 2, "u2"));

        await Capability(store, prs, "u1").RunCycleAsync(Context("DFAI"), default);

        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
    }

    private static (PullRequestCloser Closer, List<string> Checked) CloserWith(
        InMemoryTaskStore store, FakePullRequests prs, params string[] merged)
    {
        var checkedUrls = new List<string>();
        var mergedUrls = new HashSet<string>(merged);
        var closer = new PullRequestCloser(new DbTaskTracker(store), prs, (pr, _) =>
        {
            checkedUrls.Add(pr.PullRequestUrl);
            return Task.FromResult(mergedUrls.Contains(pr.PullRequestUrl));
        });
        return (closer, checkedUrls);
    }

    private sealed class RecordingTracker(ITaskTracker inner, string? parentKey = null, bool failComment = false)
        : ITaskTracker
    {
        public List<(string Key, string Text)> Comments { get; } = [];

        public async Task<IReadOnlyList<TrackedIssue>> SearchAsync(TaskQuery query, CancellationToken ct) =>
            (await inner.SearchAsync(query, ct)).Select(issue => issue with { ParentKey = parentKey }).ToList();
        public Task<TrackedIssue> GetIssueAsync(string key, CancellationToken ct) => inner.GetIssueAsync(key, ct);
        public Task<IReadOnlyList<string>> GetCommentsAsync(string key, CancellationToken ct) => inner.GetCommentsAsync(key, ct);
        public Task AddLabelAsync(string key, string label, CancellationToken ct) => inner.AddLabelAsync(key, label, ct);
        public Task RemoveLabelAsync(string key, string label, CancellationToken ct) => inner.RemoveLabelAsync(key, label, ct);
        public Task AddBlockerLabelAsync(string key, string label, CancellationToken ct) => inner.AddBlockerLabelAsync(key, label, ct);
        public Task RemoveBlockerLabelAsync(string key, string label, CancellationToken ct) => inner.RemoveBlockerLabelAsync(key, label, ct);
        public Task AddCommentAsync(string key, string text, CancellationToken ct)
        {
            if (failComment)
            {
                throw new InvalidOperationException("comment failed");
            }

            Comments.Add((key, text));
            return Task.CompletedTask;
        }
        public Task TransitionToAsync(string key, string status, CancellationToken ct) => inner.TransitionToAsync(key, status, ct);
    }

    private static async Task<(InMemoryTaskStore Store, RecordingTracker Tracker, IReadOnlyList<string> Closed)> CloseWithWebsite(
        Func<string, string?>? resolve, string? parentKey = null, bool failComment = false, bool merged = true)
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        var tracker = new RecordingTracker(new DbTaskTracker(store), parentKey, failComment);
        var closer = new PullRequestCloser(tracker, prs, (_, _) => Task.FromResult(merged), null, resolve);
        var closed = await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);
        return (store, tracker, closed);
    }

    [Fact]
    public async Task MainTaskGetsTestLinkCommentWhenClosed()
    {
        var (store, tracker, closed) = await CloseWithWebsite(_ => "https://example.com");

        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Equal(["DFAI-1"], closed);
        Assert.Equal([("DFAI-1", "The changes can be tested at https://example.com after the next deploy.")], tracker.Comments);
    }

    [Fact]
    public async Task SubTaskGetsNoTestLinkComment()
    {
        var (store, tracker, _) = await CloseWithWebsite(_ => "https://example.com", parentKey: "DFAI-0");

        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Empty(tracker.Comments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task NoUrlMeansNoComment(string? url)
    {
        var (store, tracker, _) = await CloseWithWebsite(_ => url);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Empty(tracker.Comments);

        (store, tracker, _) = await CloseWithWebsite(null);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Empty(tracker.Comments);
    }

    [Fact]
    public async Task CommentOrResolverFailureDoesNotBlockTheMove()
    {
        var (store, _, closed) = await CloseWithWebsite(_ => "https://example.com", failComment: true);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Equal(["DFAI-1"], closed);

        (store, _, closed) = await CloseWithWebsite(_ => throw new InvalidOperationException("resolver failed"));
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
        Assert.Equal(["DFAI-1"], closed);
    }

    [Fact]
    public async Task NotFullyMergedTaskGetsNoComment()
    {
        var (store, tracker, closed) = await CloseWithWebsite(_ => "https://example.com", merged: false);

        Assert.Empty(store.Moves);
        Assert.Empty(closed);
        Assert.Empty(tracker.Comments);
    }

    [Fact]
    public async Task StoredMergedRowsAreNotCheckedOnGitHub()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 2, "u2"));
        prs.States["u1"] = PullRequestState.Merged;
        prs.States["u2"] = PullRequestState.Merged;
        var (closer, checkedUrls) = CloserWith(store, prs);

        await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);

        Assert.Empty(checkedUrls);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);
    }

    [Fact]
    public async Task NewlyMergedPullRequestIsStoredAndNotCheckedAgain()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        var (closer, checkedUrls) = CloserWith(store, prs, "u1");

        await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);
        Assert.Equal([(1L, PullRequestState.Merged)], prs.Marks);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Done)], store.Moves);

        store.MoveTo("DFAI-1", TaskFlowSteps.InReview);
        checkedUrls.Clear();
        await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);
        Assert.Empty(checkedUrls);
    }

    [Fact]
    public async Task TaskWithOneOpenPullRequestStaysInReviewWhileTheMergedOneIsStored()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 2, "u2"));
        prs.States["u1"] = PullRequestState.Merged;
        var (closer, checkedUrls) = CloserWith(store, prs);

        await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);

        Assert.Equal(["u2"], checkedUrls);
        Assert.Empty(store.Moves);
        Assert.Empty(prs.Marks);
    }

    [Fact]
    public async Task ClosedWithoutMergeStillBlocksDoneWithoutAGitHubCheck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 2, "u2"));
        prs.States["u1"] = PullRequestState.Closed;
        var (closer, checkedUrls) = CloserWith(store, prs, "u2");

        await closer.CloseMergedAsync("DFAI", TaskFlowSteps.InReview, TaskFlowSteps.Done, default);

        Assert.Empty(checkedUrls);
        Assert.Empty(store.Moves);
        Assert.Empty(prs.Marks);
    }

    [Fact]
    public async Task LabelsTaskWithOpenBlockersAndRemovesLabelWhenDone()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress, "aiagent-ready");
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Add("DFAI-3", TaskFlowSteps.Done);
        store.Add("DFAI-4", TaskFlowSteps.InProgress);
        store.Link("DFAI-2", "DFAI-1");
        store.Link("DFAI-3", "DFAI-1");

        var capability = Capability(store, new FakePullRequests());
        await capability.RunCycleAsync(Context("DFAI"), default);
        await capability.RunCycleAsync(Context("DFAI"), default);

        Assert.Equal(["DFAI-2", "aiagent-ready"], store.Find("DFAI-1")!.Flags.OrderBy(f => f, StringComparer.Ordinal));
        Assert.Empty(store.Find("DFAI-4")!.Flags);

        store.MoveTo("DFAI-2", TaskFlowSteps.Done);
        await capability.RunCycleAsync(Context("DFAI"), default);

        Assert.Equal(["aiagent-ready"], store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task PreservesUserLabelsMatchingLinkedBlockers()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done, "DFAI-2", "DFAI-3", "DFAI-999");
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Add("DFAI-3", TaskFlowSteps.Done);
        store.Link("DFAI-2", "DFAI-1");
        store.Link("DFAI-3", "DFAI-1");
        var sync = new BlockedByLabelSync(new DbTaskTracker(store));

        await sync.SyncAsync("DFAI", default);
        store.MoveTo("DFAI-2", TaskFlowSteps.Done);
        await sync.SyncAsync("DFAI", default);

        Assert.Equal(["DFAI-2", "DFAI-3", "DFAI-999"], store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task PreservesManagedLabelExplicitlyAddedByUser()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Link("DFAI-2", "DFAI-1");
        var sync = new BlockedByLabelSync(new DbTaskTracker(store));

        await sync.SyncAsync("DFAI", default);
        store.AddFlag("DFAI-1", "DFAI-2");
        store.MoveTo("DFAI-2", TaskFlowSteps.Done);
        await sync.SyncAsync("DFAI", default);

        Assert.Equal(["DFAI-2"], store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task PreservesManagedLabelAlsoImportedFromJira()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Link("DFAI-2", "DFAI-1");
        var sync = new BlockedByLabelSync(new DbTaskTracker(store));

        await sync.SyncAsync("DFAI", default);
        var task = store.Find("DFAI-1")!;
        store.SetJiraKeyPendingLabelSync(task.Id, "JIRA-1", null);
        store.ReconcileJiraFlagsAndSync(store.Find("DFAI-1")!, ["DFAI-2"], null);
        store.MoveTo("DFAI-2", TaskFlowSteps.Done);
        await sync.SyncAsync("DFAI", default);

        Assert.Equal(["DFAI-2"], store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task UnblocksTaskWhenAllBlockersDone()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.ToDo);
        store.Add("DFAI-2", TaskFlowSteps.Backlog);
        store.Add("DFAI-3", TaskFlowSteps.ToDo);
        store.Add("DFAI-4", TaskFlowSteps.ToDo, "aiagent-failed");
        store.Add("DFAI-7", TaskFlowSteps.InProgress);
        store.Add("DFAI-8", TaskFlowSteps.Done);
        store.Add("DFAI-9", TaskFlowSteps.Done);
        store.Link("DFAI-9", "DFAI-1");
        store.Link("DFAI-8", "DFAI-1");
        store.Link("DFAI-9", "DFAI-2");
        store.Link("DFAI-7", "DFAI-2");
        store.Link("DFAI-9", "DFAI-4");

        await Capability(store, new FakePullRequests()).RunCycleAsync(Context("DFAI"), default);

        Assert.Equal([("DFAI-1", TaskFlowSteps.Selected)], store.Moves);
    }

    [Fact]
    public async Task UnblocksWhenBlockerIsInAnyDoneCategoryStep()
    {
        var store = new InMemoryTaskStore();
        store.SaveStep(store.Steps.Single(step => step.Key == TaskFlowSteps.Done) with
        {
            Category = TaskStepCategory.InProgress
        });
        store.SaveStep(new TaskFlowStep(
            "Verified", "Verified", "", 80, TaskStepCategory.Done, false, false, null, null, null));
        store.Add("DFAI-1", TaskFlowSteps.ToDo);
        store.Add("DFAI-2", "Verified");
        store.Add("DFAI-3", TaskFlowSteps.ToDo);
        store.Add("DFAI-4", TaskFlowSteps.Done);
        store.Link("DFAI-2", "DFAI-1");
        store.Link("DFAI-4", "DFAI-3");

        await Capability(store, new FakePullRequests()).RunCycleAsync(Context("DFAI"), default);

        Assert.Equal([("DFAI-1", TaskFlowSteps.Selected)], store.Moves);
    }

    [Fact]
    public async Task FollowsTheAutomaticMovesDefinedInTheFlow()
    {
        var store = new InMemoryTaskStore();
        // A custom step: tasks parked in "Icebox" go to To Do when their blockers are done.
        store.SaveStep(new TaskFlowStep(
            "Icebox", "Icebox", "", 5, TaskStepCategory.ToDo, false, false, null, TaskFlowSteps.ToDo, TaskAutoAdvance.BlockersDone));
        // Backlog no longer moves on its own.
        store.SaveStep(store.Steps.Single(step => step.Key == TaskFlowSteps.Backlog) with { AutoAdvanceTo = null, AutoAdvanceWhen = null });
        store.Add("DFAI-1", "Icebox");
        store.Add("DFAI-2", TaskFlowSteps.Backlog);
        store.Add("DFAI-9", TaskFlowSteps.Done);
        store.Link("DFAI-9", "DFAI-1");
        store.Link("DFAI-9", "DFAI-2");

        await Capability(store, new FakePullRequests()).RunCycleAsync(Context("DFAI"), default);

        Assert.Equal([("DFAI-1", TaskFlowSteps.ToDo)], store.Moves);
    }

    [Fact]
    public void AutomaticMovesIgnoreUnknownTargets()
    {
        var store = new InMemoryTaskStore();
        store.SaveStep(new TaskFlowStep("X", "X", "", 1, TaskStepCategory.ToDo, false, false, null, "Missing", TaskAutoAdvance.BlockersDone));
        var moves = Config(store).AutomaticMoves.Select(move => (move.Source.Key, move.Target)).ToList();

        Assert.DoesNotContain(moves, move => move.Key == "X");
        Assert.Contains((TaskFlowSteps.InReview, TaskFlowSteps.Done), moves);
        Assert.Contains((TaskFlowSteps.Backlog, TaskFlowSteps.Selected), moves);
    }

    [Fact]
    public async Task RecoveryStoresPendingPullRequestAndRejectsForeignRepository()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InReview, PullRequestTrackingRecovery.PendingLabel);
        store.AddComment("DFAI-1", "aiAgent", $"{PullRequestTrackingRecovery.PendingCommentPrefix}https://github.com/o/r/pull/5");
        var prs = new FakePullRequests();
        await Capability(store, prs).RunCycleAsync(Context("DFAI"), default);
        Assert.Equal(5, Assert.Single(prs.Records).PullRequestNumber);
        Assert.DoesNotContain(PullRequestTrackingRecovery.PendingLabel, store.Find("DFAI-1")!.Flags);

        var store2 = new InMemoryTaskStore();
        store2.Add("DFAI-1", TaskFlowSteps.InReview, PullRequestTrackingRecovery.PendingLabel);
        store2.AddComment("DFAI-1", "aiAgent", $"{PullRequestTrackingRecovery.PendingCommentPrefix}https://github.com/evil/x/pull/6");
        var prs2 = new FakePullRequests();
        await Capability(store2, prs2).RunCycleAsync(Context("DFAI"), default);
        Assert.Empty(prs2.Records);
    }

    private sealed class FakeCleaner(bool fail = false) : IPullRequestCleaner
    {
        public List<string> Cleaned { get; } = [];

        public Task<string> CloseAndDeleteBranchAsync(string token, AgentPullRequestRecord pr, CancellationToken ct)
        {
            if (fail)
            {
                throw new InvalidOperationException("boom");
            }

            Cleaned.Add(pr.PullRequestUrl);
            return Task.FromResult("closed, deleted branch.");
        }
    }

    private static ScrumMasterCapability WithCleaner(InMemoryTaskStore store, FakePullRequests prs, IPullRequestCleaner cleaner) =>
        new(() => Config(store), new DbTaskTracker(store), prs, new FakeMerge([]),
            _ => new Uri("https://github.com/o/r"), null, cleaner);

    [Fact]
    public async Task WontFixTaskClosesOpenPullRequestsOnceAndMarksCleaned()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done, WontFixCleanup.WontFixLabel);
        store.Add("DFAI-2", TaskFlowSteps.Done);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 2, "u2"));
        prs.Records.Add(new(1, "DFAI-2", "https://github.com/o/r", 3, "u3"));
        prs.States["u2"] = PullRequestState.Merged;
        var cleaner = new FakeCleaner();
        var capability = WithCleaner(store, prs, cleaner);

        await capability.RunCycleAsync(Context("DFAI"), default);
        await capability.RunCycleAsync(Context("DFAI"), default);

        Assert.Equal(["u1"], cleaner.Cleaned);
        Assert.Contains(WontFixCleanup.CleanedLabel, store.Find("DFAI-1")!.Flags);
        Assert.Equal(PullRequestState.Closed, prs.States["u1"]);
    }

    [Fact]
    public async Task WontFixCleanupFailureIsRetriedAndReportedOnce()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done, WontFixCleanup.WontFixLabel);
        var prs = new FakePullRequests();
        prs.Records.Add(new(1, "DFAI-1", "https://github.com/o/r", 1, "u1"));
        var capability = WithCleaner(store, prs, new FakeCleaner(fail: true));

        await capability.RunCycleAsync(Context("DFAI"), default);
        await capability.RunCycleAsync(Context("DFAI"), default);

        var flags = store.Find("DFAI-1")!.Flags;
        Assert.Contains(WontFixCleanup.FailedLabel, flags);
        Assert.DoesNotContain(WontFixCleanup.CleanedLabel, flags);
        Assert.Single(store.GetComments("DFAI-1"));
    }

    [Fact]
    public void BranchIsKeptWhenForkedOrBase()
    {
        Assert.Null(GitHubPullRequestCleaner.BranchSkipReason("feat", "o/r", "o/r", "main"));
        Assert.NotNull(GitHubPullRequestCleaner.BranchSkipReason("feat", "x/r", "o/r", "main"));
        Assert.NotNull(GitHubPullRequestCleaner.BranchSkipReason("main", "o/r", "o/r", "main"));
    }

    [Fact]
    public async Task OnlyRunsWhenScrumMasterCapabilityEnabled()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.ToDo);
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.Link("DFAI-2", "DFAI-1");
        var repo = new FakeRepository();
        var loop = new AgentLoop(
            1, repo, [Capability(store, new FakePullRequests())], new AlwaysLock(), TimeSpan.FromMilliseconds(10));

        await loop.RunCycleAsync(default);
        Assert.Empty(store.Moves);

        repo.Capabilities = [AgentCapabilityKind.ScrumMaster];
        await loop.RunCycleAsync(default);
        Assert.Equal([("DFAI-1", TaskFlowSteps.Selected)], store.Moves);
    }

    [Fact]
    public void CapabilitiesRunScrumMasterFirstAndJiraLast()
    {
        var order = Enum.GetValues<AgentCapabilityKind>().OrderBy(kind => kind).ToList();
        Assert.Equal(AgentCapabilityKind.ScrumMaster, order.First());
        Assert.Equal(AgentCapabilityKind.Jira, order.Last());
    }

    [Fact]
    public async Task TrackerUsesFlagsAndStepsOfTheStore()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        var tracker = new DbTaskTracker(store);

        await tracker.AddLabelAsync("DFAI-1", "aiagent-picked", default);
        await tracker.TransitionToAsync("DFAI-1", "In Review", default);
        await tracker.AddCommentAsync("DFAI-1", "hello", default);
        var issue = await tracker.GetIssueAsync("DFAI-1", default);

        Assert.Equal(TaskFlowSteps.InReview, issue.StatusName);
        Assert.Equal(["aiagent-picked"], issue.Labels);
        Assert.Equal(["hello"], await tracker.GetCommentsAsync("DFAI-1", default));
        Assert.Equal("aiAgent", Assert.Single(store.GetComments("DFAI-1")).Author);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tracker.TransitionToAsync("DFAI-1", "Nowhere", default));
    }

    internal sealed class AlwaysLock : IAgentClaimLock
    {
        public IDisposable? TryAcquire(long agentId, string issueKey) => new Handle();
        private sealed class Handle : IDisposable { public void Dispose() { } }
    }
}
