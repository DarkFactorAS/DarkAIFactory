using System.Net;
using System.Text;
using AiAgent.Capabilities.Builder;
using AiAgent.Core;
using AiAgent.GitHub;
using AiAgent.Repositories;
using AiAgent.Runner;

namespace AiAgent.Tests;

public sealed class BuilderCapabilityTests : IDisposable
{
    private static readonly Uri RepoUrl = new("https://github.com/o/r");
    private readonly string root = Path.Combine(Path.GetTempPath(), "builder-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private sealed class FakeJira(params BuilderIssue[] issues) : IBuilderTasks
    {
        public List<string> Calls { get; } = [];
        public BuilderIssue? Refreshed { get; set; }
        public List<string> Comments { get; } = [];
        public Task<IReadOnlyList<BuilderIssue>> FindWorkAsync(TaskQuery query, CancellationToken ct)
        {
            Calls.Add($"find:{string.Join(',', query.ProjectKeys)}|{string.Join(',', query.Steps)}|+{string.Join(',', query.RequiredFlags)}|-{string.Join(',', query.ExcludedFlags)}");
            return Task.FromResult<IReadOnlyList<BuilderIssue>>(issues);
        }
        public Task<BuilderIssue> GetIssueAsync(string key, CancellationToken ct)
        { Calls.Add("get"); var first = Calls.Count(c => c == "get") == 1; return Task.FromResult(first ? issues.First(i => i.Key == key) : Refreshed ?? issues.First(i => i.Key == key)); }
        public Task<IReadOnlyList<string>> GetCommentsAsync(string key, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(Comments);
        public Task AddLabelAsync(string key, string label, CancellationToken ct) { Calls.Add("label+:" + label); return Task.CompletedTask; }
        public Task RemoveLabelAsync(string key, string label, CancellationToken ct) { Calls.Add("label-:" + label); return Task.CompletedTask; }
        public Task AddCommentAsync(string key, string text, CancellationToken ct) { Calls.Add("comment:" + text); return Task.CompletedTask; }
        public Task TransitionToAsync(string key, string status, CancellationToken ct) { Calls.Add("transition:" + status); return Task.CompletedTask; }
        public void Dispose() { }
    }

    private sealed class FakePlans(AgentPlan? plan, AgentPlan? shared = null) : IAgentPlanRepository
    {
        public AgentPlan? Get(long agentId, string jiraKey) => plan;
        public AgentPlan? FindPostedForIssue(string jiraKey, string requirementsHash) =>
            shared is { PostedToJira: true } p && p.RequirementsHash == requirementsHash && p.Plan != "" ? p : null;
        public void Save(AgentPlan p) { }
        public void MarkPostedToJira(long agentId, string jiraKey, string requirementsHash) { }
        public void ReplacePlan(long agentId, string jiraKey, string requirementsHash, string updatedPlan) { }
        public void RebindProject(long agentId, string jiraKey, long managerProjectId) { }
        public void MarkHumanGated(long agentId, string jiraKey, string reason) { }
        public bool? IsHumanGated(string jiraKey) => null;
    }

    private sealed class FakeRunner(int exitCode = 0, string output = "done") : IRunnerClient
    {
        public List<RunnerRequest> Requests { get; } = [];
        public Task<RunnerResponse> RunAsync(RunnerRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new RunnerResponse(exitCode, output, null, null, 1));
        }
    }

    private sealed class Git(bool changes = true) : IGitRunner
    {
        public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, bool creds, CancellationToken ct, bool allowExitCodeOne = false)
        {
            if (args[0] == "diff" && args.Contains("--name-only")) return Task.FromResult(new GitResult(0, "a.cs\0", ""));
            if (args[0] == "diff") return Task.FromResult(new GitResult(changes ? 1 : 0, "", ""));
            return Task.FromResult(new GitResult(0, "", ""));
        }
    }

    private sealed class Prs : IAgentPullRequestRepository
    {
        public List<AgentPullRequestRecord> Items { get; } = [];
        public void Record(AgentPullRequestRecord pr) => Items.Add(pr);
        public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) => Items;
    }

    private sealed class GitHubStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = request.Method == HttpMethod.Get
                ? "{\"default_branch\":\"main\"}"
                : "{\"html_url\":\"https://github.com/o/r/pull/9\",\"number\":9}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static BuilderSettings Settings() => new(
        "repo-token", "", "Selected for Development",
        "aiagent-picked", "aiagent-failed", "aiagent-analyzed", "aiagent-ignored",
        "In Progress", "In Review", "Done");

    private static BuilderIssue Issue(string summary = "Do it") =>
        new("DFAI-1", summary, "desc", "Selected for Development") { Labels = ["aiagent-analyzed"] };

    private static AgentPlan CurrentPlan(BuilderIssue issue, bool posted = true) => new(
        1, 1, issue.Key, "the plan", posted, ManagerPlan.Fingerprint(issue.Summary, issue.Description, RepoUrl));

    private (BuilderCapability Capability, Prs Prs) Create(
        FakeJira jira, AgentPlan? plan, FakeRunner runner, BuilderSettings? settings = null, bool changes = true,
        AgentPlan? sharedPlan = null)
    {
        var prs = new Prs();
        var capability = new BuilderCapability(
            () => settings ?? Settings(),
            () => [new ManagerProject(1, "DFAI", RepoUrl.AbsoluteUri)],
            new FakePlans(plan, sharedPlan),
            _ => jira,
            (url, s) => new GitHubCore(new Git(changes), url, "token", prs, new GitHubStub()),
            runner,
            root);
        return (capability, prs);
    }

    private sealed class FreeLock : IAgentClaimLock
    {
        public IDisposable? TryAcquire(long agentId, string issueKey) => new Handle();
        private sealed class Handle : IDisposable { public void Dispose() { } }
    }

    private static AgentContext Context() => new(
        new AgentDefinition(1, "agent", "role", "behavior", "Claude", null, true, false), ["DFAI"], new FreeLock());

    [Fact]
    public async Task PlannedIssueEndsAsPullRequestAndInReview()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(RunnerModes.Implement, request.Mode);
        Assert.Contains("the plan", request.Prompt);
        Assert.Contains("no usable Git metadata", request.Prompt);
        var record = Assert.Single(prs.Items);
        Assert.Equal("https://github.com/o/r/pull/9", record.PullRequestUrl);
        Assert.Contains("label+:aiagent-picked", jira.Calls);
        Assert.Equal("transition:In Review", jira.Calls[^1]);
        Assert.DoesNotContain("label+:aiagent-failed", jira.Calls);
        Assert.Contains(jira.Calls, c => c.StartsWith("find:") && c.Contains("aiagent-analyzed") && c.Contains("aiagent-picked"));
    }

    [Fact]
    public async Task BuilderReleasesTheIssueClaimWhenDone()
    {
        var issue = Issue();
        var claims = new TrackingClaimLock();
        var (capability, _) = Create(new FakeJira(issue), CurrentPlan(issue), new FakeRunner());

        await capability.RunCycleAsync(new AgentContext(Context().Agent, ["DFAI"], claims), default);

        claims.AssertAllReleased();
    }

    [Fact]
    public async Task BuilderReleasesTheIssueClaimWhenImplementationFailsOrIsSkipped()
    {
        var issue = Issue();
        var failed = new TrackingClaimLock();
        var (failing, _) = Create(new FakeJira(issue), CurrentPlan(issue), new FakeRunner(exitCode: 1));
        await failing.RunCycleAsync(new AgentContext(Context().Agent, ["DFAI"], failed), default);
        failed.AssertAllReleased();

        var skipped = new TrackingClaimLock();
        var (noPlan, _) = Create(new FakeJira(issue), null, new FakeRunner());
        await noPlan.RunCycleAsync(new AgentContext(Context().Agent, ["DFAI"], skipped), default);
        skipped.AssertAllReleased();
    }

    [Fact]
    public async Task StaleOrUnpostedPlanBlocksImplementation()
    {
        var issue = Issue();
        foreach (var plan in new[] { CurrentPlan(issue, posted: false), CurrentPlan(Issue("Old title")) })
        {
            var jira = new FakeJira(issue);
            var runner = new FakeRunner();
            var (capability, prs) = Create(jira, plan, runner);
            await capability.RunCycleAsync(Context(), default);
            Assert.Empty(runner.Requests);
            Assert.Empty(prs.Items);
            Assert.DoesNotContain("label+:aiagent-picked", jira.Calls);
        }
    }

    [Fact]
    public async Task PostedPlanFromAnotherAgentIsUsed()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var other = CurrentPlan(issue) with { AgentId = 2 };
        var (capability, prs) = Create(jira, null, runner, sharedPlan: other);

        await capability.RunCycleAsync(Context(), default);

        Assert.Contains("transition:In Progress", jira.Calls);
        Assert.Single(prs.Items);
        Assert.DoesNotContain(jira.Calls, c => c.StartsWith("comment:") && c.Contains("Skipping") );
        Assert.DoesNotContain("label+:ai-ignored", jira.Calls);
    }

    [Fact]
    public async Task UnusablePlanFromAnotherAgentIsIgnored()
    {
        var issue = Issue();
        foreach (var other in new[] { CurrentPlan(issue, posted: false) with { AgentId = 2 }, CurrentPlan(Issue("Old title")) with { AgentId = 2 } })
        {
            var jira = new FakeJira(issue);
            var runner = new FakeRunner();
            var (capability, _) = Create(jira, null, runner, sharedPlan: other);
            await capability.RunCycleAsync(Context(), default);
            Assert.Empty(runner.Requests);
            Assert.DoesNotContain("transition:In Progress", jira.Calls);
            Assert.Contains("label+:ai-ignored", jira.Calls);
        }
    }

    [Fact]
    public async Task OwnPlanTakesPriorityOverOtherAgentsPlan()
    {
        var issue = Issue();
        var runner = new FakeRunner();
        var other = CurrentPlan(issue) with { AgentId = 2, Plan = "other plan" };
        var (capability, _) = Create(new FakeJira(issue), CurrentPlan(issue), runner, sharedPlan: other);
        await capability.RunCycleAsync(Context(), default);
        var request = Assert.Single(runner.Requests);
        Assert.Contains("the plan", request.Prompt);
        Assert.DoesNotContain("other plan", request.Prompt);
    }

    [Fact]
    public async Task MissingPlanAlwaysWaits()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, null, runner);
        await capability.RunCycleAsync(Context(), default);
        Assert.Empty(runner.Requests);
        Assert.Empty(prs.Items);
    }

    [Fact]
    public async Task ChangedRequirementsFailTheIssue()
    {
        var issue = Issue();
        var jira = new FakeJira(issue) { Refreshed = Issue("Changed") };
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);
        await capability.RunCycleAsync(Context(), default);
        Assert.Empty(runner.Requests);
        Assert.Empty(prs.Items);
        Assert.Contains("label+:aiagent-failed", jira.Calls);
    }

    [Fact]
    public async Task RunnerFailureLabelsIssueFailedWithoutPullRequest()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var (capability, prs) = Create(jira, CurrentPlan(issue), new FakeRunner(exitCode: 1));
        await capability.RunCycleAsync(Context(), default);
        Assert.Empty(prs.Items);
        Assert.Contains("label+:aiagent-failed", jira.Calls);
        Assert.DoesNotContain("transition:In Review", jira.Calls);
        Assert.Contains(jira.Calls, c => c.StartsWith("comment:") && c.Contains("could not complete"));
    }

    [Fact]
    public async Task NoChangesMeansNoPullRequest()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var (capability, prs) = Create(jira, CurrentPlan(issue), new FakeRunner(), changes: false);
        await capability.RunCycleAsync(Context(), default);
        Assert.Empty(prs.Items);
        Assert.DoesNotContain("transition:In Review", jira.Calls);
    }

    [Fact]
    public async Task SubTaskTargetsParentBranch()
    {
        var issue = Issue() with { ParentKey = "DFAI-154" };
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var (capability, _) = Create(jira, CurrentPlan(issue), runner);
        await capability.RunCycleAsync(Context(), default);
        Assert.Contains("aiagent/parent/DFAI-154", runner.Requests[0].Prompt);
    }

    [Fact]
    public async Task FailingClaimSkipsIssue()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var (capability, _) = Create(jira, CurrentPlan(issue), runner);
        var context = new AgentContext(Context().Agent, ["DFAI"], new NoLock());
        await capability.RunCycleAsync(context, default);
        Assert.Empty(runner.Requests);
        Assert.DoesNotContain("label+:aiagent-picked", jira.Calls);
    }

    [Fact]
    public async Task OtherProjectKeysAreNotProcessed()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var (capability, _) = Create(jira, CurrentPlan(issue), new FakeRunner());
        var context = new AgentContext(Context().Agent, ["OTHER"], new FreeLock());
        await capability.RunCycleAsync(context, default);
        Assert.Empty(jira.Calls);
    }

    private const string ApprovalLabel = "aiagent-awaiting-approval";
    private const string ApprovedLabel = "aiagent-approved";
    private const string Question = "Drop the legacy table?";

    private static string NeedsApprovalOutput(string? question = Question) =>
        question is null
            ? "{\"outcome\":\"needs_approval\"}"
            : "{\"outcome\":\"needs_approval\",\"question\":\"" + question + "\"}";

    [Fact]
    public async Task NeedsApprovalWithQuestionHoldsTheIssueWithoutFailureOrPullRequest()
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var runner = new FakeRunner(output: NeedsApprovalOutput());
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        Assert.Contains("label+:" + ApprovalLabel, jira.Calls);
        Assert.DoesNotContain("label+:aiagent-failed", jira.Calls);
        Assert.Contains("label-:aiagent-picked", jira.Calls);
        Assert.Contains("comment:" + Question, jira.Calls);
        Assert.Empty(prs.Items);
        Assert.DoesNotContain("transition:In Review", jira.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NeedsApprovalWithoutQuestionFollowsTheNormalFailurePath(string? question)
    {
        var issue = Issue();
        var jira = new FakeJira(issue);
        var (capability, prs) = Create(jira, CurrentPlan(issue), new FakeRunner(output: NeedsApprovalOutput(question)));

        await capability.RunCycleAsync(Context(), default);

        Assert.Contains("label+:aiagent-failed", jira.Calls);
        Assert.DoesNotContain("label+:" + ApprovalLabel, jira.Calls);
        Assert.Empty(prs.Items);
    }

    [Fact]
    public async Task ApprovalLabelWithoutApprovedLabelIsIneligibleEvenWithAComment()
    {
        var issue = Issue() with { Labels = ["aiagent-analyzed", ApprovalLabel] };
        var jira = new FakeJira(issue);
        jira.Comments.Add("Yes, go ahead.");
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        Assert.Empty(runner.Requests);
        Assert.Empty(prs.Items);
        Assert.DoesNotContain("label+:aiagent-picked", jira.Calls);
    }

    [Fact]
    public void BuildQueryExcludesApprovalLabelSoDualLabelledIssuesAreNotPolled()
    {
        var query = BuilderCapability.BuildQuery(Settings(), "PROJ", ApprovalLabel);

        // Production polling excludes every issue carrying the approval label, so the fake-driven resume test
        // below bypasses the query (FakeJira returns all issues); it only exercises ProcessAsync's resume handling.
        Assert.Contains(ApprovalLabel, query.ExcludedFlags);
    }

    [Fact]
    public async Task ApprovalLabelWithApprovedLabelIsEligibleAndConsumesBothLabels()
    {
        var issue = Issue() with { Labels = ["aiagent-analyzed", ApprovalLabel, ApprovedLabel] };
        var jira = new FakeJira(issue);
        jira.Comments.Add(Question);
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        var request = Assert.Single(runner.Requests);
        Assert.Contains("label-:" + ApprovalLabel, jira.Calls);
        Assert.Contains("label-:" + ApprovedLabel, jira.Calls);
        Assert.Contains("Approved by a human: proceed", request.Prompt);
        Assert.DoesNotContain(Question, request.Prompt);
        Assert.Single(prs.Items);
    }

    [Fact]
    public async Task NormalRunPromptHasNoApprovedLine()
    {
        var issue = Issue();
        var runner = new FakeRunner();
        var (capability, _) = Create(new FakeJira(issue), CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        Assert.DoesNotContain("Approved by a human: proceed", Assert.Single(runner.Requests).Prompt);
    }

    [Fact]
    public async Task FailedIssueIsNotResumedEvenWithBothApprovalLabels()
    {
        var issue = Issue() with { Labels = ["aiagent-analyzed", ApprovalLabel, ApprovedLabel, "aiagent-failed"] };
        var jira = new FakeJira(issue);
        var runner = new FakeRunner();
        var (capability, prs) = Create(jira, CurrentPlan(issue), runner);

        await capability.RunCycleAsync(Context(), default);

        Assert.Empty(runner.Requests);
        Assert.Empty(prs.Items);
        Assert.DoesNotContain("label+:aiagent-picked", jira.Calls);
        Assert.DoesNotContain("label-:" + ApprovedLabel, jira.Calls);
    }
}
