using AiTeam.Tasks;
using AiAgent.Capabilities.Planning;
using AiAgent.Core;
using AiAgent.Providers;
using AiAgent.Repositories;

namespace AiAgent.Tests;

internal sealed class FakePlanRepository : IAgentPlanRepository
{
    public Dictionary<string, AgentPlan> Plans { get; } = [];
    public AgentPlan? Get(long agentId, string jiraKey) => Plans.GetValueOrDefault(jiraKey);
    public AgentPlan? FindPostedForIssue(string jiraKey, string requirementsHash) =>
        Plans.GetValueOrDefault(jiraKey) is { PostedToJira: true } p && p.RequirementsHash == requirementsHash && p.Plan != "" ? p : null;
    public void Save(AgentPlan plan) => Plans[plan.JiraKey] = plan;
    public void MarkPostedToJira(long agentId, string jiraKey, string requirementsHash) =>
        Plans[jiraKey] = Plans[jiraKey] with { PostedToJira = true };
    public void ReplacePlan(long agentId, string jiraKey, string requirementsHash, string plan) =>
        Plans[jiraKey] = Plans[jiraKey] with { Plan = plan };
    public void RebindProject(long agentId, string jiraKey, long managerProjectId) =>
        Plans[jiraKey] = Plans[jiraKey] with { ManagerProjectId = managerProjectId };
    public Dictionary<string, string> Gated { get; } = [];
    public void MarkHumanGated(long agentId, string jiraKey, string reason) => Gated.TryAdd(jiraKey, reason);
    public bool? IsHumanGated(string jiraKey) => Plans.ContainsKey(jiraKey) ? Gated.ContainsKey(jiraKey) : null;
}

internal sealed class FakePlanningJira : IPlanningTasks
{
    public Dictionary<string, JiraIssue> Issues { get; } = [];
    public Dictionary<string, List<string>> Comments { get; } = [];
    public List<string> Transitions { get; } = [];
    public List<TaskQuery> Queries { get; } = [];

    // Keys returned by every search regardless of the step filter (to exercise issues outside the queried step).
    public HashSet<string> AlwaysReturned { get; } = [];
    private const string CorrelationPrefix = "test-correlation-";
    private int _nextSubtask = 100;

    public List<string> CreatedTasks { get; } = [];
    public List<(string Blocker, string Blocked)> Links { get; } = [];
    public int? FailCreateTaskAttempt { get; set; }
    private int _createTaskAttempts;

    public Task<IReadOnlyList<JiraIssue>> SearchAsync(TaskQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        // Like the task store, a step filter only returns tasks in that step.
        return Task.FromResult<IReadOnlyList<JiraIssue>>(Issues.Values
            .Where(issue => query.Steps.Count == 0 || query.Steps.Contains(issue.StatusName)
                || AlwaysReturned.Contains(issue.Key))
            .ToList());
    }

    public Task<string> CreateTaskAsync(
        string projectKey, string summary, string description, string correlationId, CancellationToken cancellationToken)
    {
        if (++_createTaskAttempts == FailCreateTaskAttempt)
        {
            throw new HttpRequestException("Jira create failed.");
        }

        var key = $"{projectKey}-{_nextSubtask++}";
        Issues[key] = new JiraIssue(key, summary, description, "ToDo")
        {
            UpdatedAt = "u", Labels = [CorrelationPrefix + correlationId]
        };
        CreatedTasks.Add(key);
        return Task.FromResult(key);
    }

    public Task<string?> FindTaskByCorrelationIdAsync(
        string projectKey, string correlationId, CancellationToken cancellationToken) =>
        Task.FromResult(Issues.Values
            .FirstOrDefault(issue => issue.Labels.Contains(CorrelationPrefix + correlationId))?.Key);

    public Task<JiraIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult(Issues[issueKey]);

    public Dictionary<string, List<TaskComment>> Conversations { get; } = [];

    public Task<IReadOnlyList<TaskComment>> GetConversationAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TaskComment>>(Conversations.GetValueOrDefault(issueKey) ?? []);

    public Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(Comments.GetValueOrDefault(issueKey) ?? []);

    public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        var issue = Issues[issueKey];
        if (!issue.Labels.Contains(label))
        {
            Issues[issueKey] = issue with { Labels = [.. issue.Labels, label] };
        }

        return Task.CompletedTask;
    }

    public Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        var issue = Issues[issueKey];
        Issues[issueKey] = issue with { Labels = issue.Labels.Where(l => l != label).ToArray() };
        return Task.CompletedTask;
    }

    public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken)
    {
        if (!Comments.TryGetValue(issueKey, out var list))
        {
            Comments[issueKey] = list = [];
        }

        list.Add(text);
        return Task.CompletedTask;
    }

    public Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken)
    {
        Transitions.Add($"{issueKey}->{statusName}");
        Issues[issueKey] = Issues[issueKey] with { StatusName = statusName };
        return Task.CompletedTask;
    }

    public int? FailCreateSubtaskAttempt { get; set; }
    private int _createSubtaskAttempts;
    public List<string> CreatedSubtasks { get; } = [];

    public Task<string> CreateSubtaskAsync(
        string parentKey, string summary, string description, CancellationToken cancellationToken,
        string? correlationId = null)
    {
        if (++_createSubtaskAttempts == FailCreateSubtaskAttempt)
        {
            throw new HttpRequestException("Create sub-task failed.");
        }

        var key = $"DFAI-{_nextSubtask++}";
        Issues[key] = new JiraIssue(key, summary, description, "Selected")
        {
            ParentKey = parentKey, UpdatedAt = "u",
            Labels = correlationId is null ? [] : [CorrelationPrefix + correlationId]
        };
        CreatedSubtasks.Add(key);
        return Task.FromResult(key);
    }

    public Task LinkIssuesAsync(string blockerKey, string blockedKey, CancellationToken cancellationToken)
    {
        Links.Add((blockerKey, blockedKey));
        if (Issues.TryGetValue(blockedKey, out var blocked))
        {
            Issues[blockedKey] = blocked with
            {
                Blockers = [.. blocked.Blockers, new JiraBlocker(blockerKey, Issues[blockerKey].StatusName)]
            };
        }

        return Task.CompletedTask;
    }
}

internal sealed class FakePlanningRunner(Func<JiraIssue, string> plan) : IPlanningRunner
{
    public Func<JiraIssue, string>? Respond { get; set; }
    public List<string> Planned { get; } = [];
    public bool FailParentPullRequest { get; set; }
    public Task<string> GeneratePlanAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        JiraIssue issue, CancellationToken cancellationToken)
    {
        Planned.Add(issue.Key);
        return Task.FromResult((Respond ?? plan)(issue));
    }

    public List<string> Discussed { get; } = [];
    public Func<JiraIssue, string> Discuss { get; set; } = _ => "reply";

    public Task<string> DiscussAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        JiraIssue issue, CancellationToken cancellationToken)
    {
        Discussed.Add(issue.Key);
        return Task.FromResult(Discuss(issue));
    }

    public List<string> Sparred { get; } = [];
    public Func<JiraIssue, string> SparringSubtasks { get; set; } = _ => "";

    public Task<string> GenerateSparringSubtasksAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        JiraIssue issue, CancellationToken cancellationToken)
    {
        Sparred.Add(issue.Key);
        return Task.FromResult(SparringSubtasks(issue));
    }

    public Task<string> CreateParentPullRequestAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        string headBranch, string issueKey, string summary, CancellationToken cancellationToken) =>
        FailParentPullRequest
            ? throw new HttpRequestException("PR failed.")
            : Task.FromResult("https://github.com/o/r/pull/1");
}

internal sealed class OpenLock : IAgentClaimLock
{
    public IDisposable? TryAcquire(long agentId, string issueKey) => new Handle();
    private sealed class Handle : IDisposable { public void Dispose() { } }
}

public sealed class PlanningTests
{
    private const string Repo = "https://github.com/o/r";

    private static WorkflowLabels Labels() => new("aiagent", new Dictionary<string, string>
    {
        ["PickupLabel"] = "aiagent-picked",
        ["FailureLabel"] = "aiagent-failed",
        ["AnalyzedLabel"] = "aiagent-analyzed",
        ["PlannedLabel"] = "aiagent-planned",
        ["IgnoredLabel"] = "aiagent-ignored"
    });

    private static IntegrationSettings Settings(bool autoApprove = true) => new()
    {
        Jira = new JiraSettings { JiraAutoApproveSmallChanges = autoApprove.ToString() }
    };

    private static JiraIssue Issue(string key = "DFAI-1", params string[] labels) =>
        new(key, "Add feature", "Do the thing", "Selected")
        {
            UpdatedAt = "2026-01-01", Labels = labels
        };

    private static string Fingerprint(JiraIssue issue) =>
        ManagerPlan.Fingerprint(issue.Summary, issue.Description, new Uri(Repo));

    private sealed class Fixture
    {
        public FakePlanningJira Jira { get; } = new();
        public FakePlanRepository Plans { get; } = new();
        public FakePlanningRunner Runner { get; }
        public PlanningCapability Capability { get; }
        public AgentContext Context { get; } = new(
            new AgentDefinition(7, "a", "role", "behavior", "claude", null, true, false), ["DFAI"], new OpenLock());

        public Fixture(string plan, bool autoApprove = true, params JiraIssue[] issues)
        {
            foreach (var issue in issues)
            {
                Jira.Issues[issue.Key] = issue;
            }

            Runner = new FakePlanningRunner(_ => plan);
            Capability = new PlanningCapability(
                () => Settings(autoApprove),
                Labels,
                () => [new ManagerProject(5, "DFAI", Repo), new ManagerProject(6, "OTHER", Repo)],
                Plans,
                _ => Jira,
                Runner);
        }

        public Task RunAsync() => Capability.RunCycleAsync(Context, default);
    }

    [Fact]
    public async Task SmallPlanIsStoredWithFingerprintAndLabelled()
    {
        var issue = Issue();
        var f = new Fixture("""{"decision":"small","plan":"Change file X."}""", true, issue);
        await f.RunAsync();

        var stored = f.Plans.Plans["DFAI-1"];
        Assert.Equal(Fingerprint(issue), stored.RequirementsHash);
        Assert.Equal("Change file X.", stored.Plan);
        Assert.True(stored.PostedToJira);
        Assert.Equal(7, stored.AgentId);
        Assert.Equal(5, stored.ManagerProjectId);
        Assert.Contains("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
        Assert.Contains("aiagent-planned", f.Jira.Issues["DFAI-1"].Labels);
        Assert.Contains(f.Jira.Comments["DFAI-1"], c => c.Contains("Change file X."));
    }

    private static TaskComment UserComment(string body) =>
        new(1, 1, "thor", body, DateTime.UtcNow, false) { AuthorType = TaskCommentAuthor.User };

    private const string SmallPlan = "{\"decision\":\"small\",\"plan\":\"P\"}";

    [Fact]
    public async Task TechDiscussionRepliesInTheThreadAndDoesNotAdvanceTheTask()
    {
        var f = new Fixture(SmallPlan, true, Issue("DFAI-1", TechDiscussion.Flag, "aiagent-planned"));
        f.Jira.Conversations["DFAI-1"] = [UserComment("Should we cache this?")];
        f.Runner.Discuss = _ => "Which cache layer do you prefer?";

        await f.RunAsync();

        Assert.Equal(["DFAI-1"], f.Runner.Discussed);
        Assert.Contains("Which cache layer do you prefer?", Assert.Single(f.Jira.Comments["DFAI-1"]));
        var issue = f.Jira.Issues["DFAI-1"];
        Assert.DoesNotContain(TechDiscussion.Flag, issue.Labels);
        Assert.DoesNotContain("aiagent-analyzed", issue.Labels);
        Assert.Equal("Selected", issue.StatusName);
        Assert.Empty(f.Jira.Transitions);
    }

    [Fact]
    public async Task TechDiscussionSignalsWhenThereAreNoMoreQuestions()
    {
        var f = new Fixture(SmallPlan, true, Issue("DFAI-1", TechDiscussion.Flag, "aiagent-planned"));
        f.Jira.Conversations["DFAI-1"] = [UserComment("Use Redis.")];
        f.Runner.Discuss = _ => "Plan updated to use Redis.\n" + TechDiscussion.NoMoreQuestionsMarker;

        await f.RunAsync();

        var reply = Assert.Single(f.Jira.Comments["DFAI-1"]);
        Assert.Contains("Plan updated to use Redis.", reply);
        Assert.Contains("No more questions", reply);
        Assert.DoesNotContain(TechDiscussion.NoMoreQuestionsMarker, reply);
        Assert.Empty(f.Jira.Transitions);
    }

    [Fact]
    public async Task TechDiscussionIsSkippedWithoutTheFlag()
    {
        var f = new Fixture(SmallPlan, true, Issue("DFAI-1", "aiagent-planned"));
        f.Jira.Conversations["DFAI-1"] = [UserComment("hello")];

        await f.RunAsync();

        Assert.Empty(f.Runner.Discussed);
    }

    [Fact]
    public void TechDiscussionPromptForbidsImplementingAndHandingOver()
    {
        var prompt = TechDiscussion.BuildPrompt(Issue());
        Assert.Contains("never hand the task to the builder", prompt);
        Assert.Contains("do not implement code", prompt);
        Assert.Contains(TechDiscussion.NoMoreQuestionsMarker, prompt);
    }

    private static JiraIssue SparringIssue(string step, params string[] labels) =>
        new("DFAI-1", "Pick a cache", "Discuss how to cache the board.", step)
        {
            UpdatedAt = "2026-01-01", Labels = [SparringFlags.Sparring, .. labels]
        };

    [Fact]
    public async Task SparringTaskOpensTheDiscussionFromItsDescription()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Backlog", TechDiscussion.Flag));
        string? prompt = null;
        f.Runner.Discuss = issue =>
        {
            prompt = TechDiscussion.BuildPrompt(issue);
            return "Which data changes most often?";
        };

        await f.RunAsync();

        Assert.Equal(["DFAI-1"], f.Runner.Discussed);
        Assert.Contains("Reply to the task description", prompt);
        Assert.Contains("sparring task", prompt);
        Assert.Contains("Which data changes most often?", Assert.Single(f.Jira.Comments["DFAI-1"]));
        var issue = f.Jira.Issues["DFAI-1"];
        Assert.DoesNotContain(SparringFlags.Ready, issue.Labels);
        Assert.DoesNotContain(TechDiscussion.Flag, issue.Labels);
        Assert.Empty(f.Runner.Planned);
        Assert.Empty(f.Jira.Transitions);
    }

    [Fact]
    public async Task SparringTaskBecomesReadyWhenThereAreNoMoreQuestions()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Backlog", TechDiscussion.Flag));
        f.Jira.Conversations["DFAI-1"] = [UserComment("Use Redis with a 5 minute TTL.")];
        f.Runner.Discuss = _ => "Agreed.\n" + TechDiscussion.NoMoreQuestionsMarker;

        await f.RunAsync();

        Assert.Contains(SparringFlags.Ready, f.Jira.Issues["DFAI-1"].Labels);
        var reply = Assert.Single(f.Jira.Comments["DFAI-1"]);
        Assert.Contains("Approve Plan", reply);
        Assert.DoesNotContain(TechDiscussion.NoMoreQuestionsMarker, reply);
    }

    [Fact]
    public async Task SparringTaskLosesReadyWhenNewQuestionsComeUp()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Backlog", TechDiscussion.Flag, SparringFlags.Ready));
        f.Jira.Conversations["DFAI-1"] =
        [
            new(1, 1, "aiAgent", "Earlier reply", DateTime.UtcNow, false),
            UserComment("Actually, it must also work offline.")
        ];
        f.Runner.Discuss = _ => "How long may offline data be stale?";

        await f.RunAsync();

        Assert.DoesNotContain(SparringFlags.Ready, f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task SparringTaskWithoutApprovalIsNeverTriaged()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Ready));

        await f.RunAsync();

        Assert.Empty(f.Runner.Planned);
        Assert.Empty(f.Runner.Sparred);
        Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task ApprovedSparringCreatesSubtasksThatGoStraightToTheBuilder()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Ready, SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => """
            {"decision":"split","plan":"Cache the board in Redis.","subtasks":[
              {"title":"Add cache","description":"Add RedisCache in shared/Cache.cs. Done when tests pass.","dependsOn":[]},
              {"title":"Use cache","description":"Read the board through RedisCache in BoardService.cs.","dependsOn":["Add cache"]}]}
            """;

        await f.RunAsync();

        Assert.Equal(["DFAI-1"], f.Runner.Sparred);
        Assert.Empty(f.Runner.Planned);
        var subtasks = f.Jira.Issues.Values.Where(issue => issue.ParentKey == "DFAI-1").OrderBy(issue => issue.Key).ToList();
        Assert.Equal(2, subtasks.Count);
        // No triage and no questions: the first sub-task is released to the builder with the approved description.
        Assert.Contains("aiagent-analyzed", subtasks[0].Labels);
        Assert.DoesNotContain("aiagent-analyzed", subtasks[1].Labels);
        Assert.Contains("Add RedisCache", f.Plans.Plans[subtasks[0].Key].Plan);
        Assert.StartsWith(TriageResult.MarkerFor(TriageDecision.Split), f.Plans.Plans["DFAI-1"].Plan);

        // Later cycles only release sub-tasks; the sub-tasks are never generated again.
        await f.RunAsync();
        Assert.Equal(["DFAI-1"], f.Runner.Sparred);
        Assert.Empty(f.Runner.Planned);
    }

    private const string ThreeSparringSubtasks = """
        {"decision":"split","plan":"Cache the board.","subtasks":[
          {"title":"A","description":"Do A in a.cs.","dependsOn":[]},
          {"title":"B","description":"Do B in b.cs.","dependsOn":["A"]},
          {"title":"C","description":"Do C in c.cs.","dependsOn":[]}]}
        """;

    [Fact]
    public async Task ApprovedSparringResumesAfterAFailureWithoutDuplicatingSubtasks()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => ThreeSparringSubtasks;
        f.Jira.FailCreateSubtaskAttempt = 2;

        await f.RunAsync();

        // The first sub-task is created and recorded on the main task before the failure.
        Assert.Single(f.Jira.CreatedSubtasks);
        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);
        var checkpoint = f.Plans.Plans["DFAI-1"].Plan;
        Assert.StartsWith("[triage:sparring_subtasks]", checkpoint);
        Assert.Contains(f.Jira.CreatedSubtasks[0], checkpoint);

        await f.Jira.RemoveLabelAsync("DFAI-1", "aiagent-failed", default);
        await f.RunAsync();

        Assert.Equal(["DFAI-1"], f.Runner.Sparred);
        Assert.Equal(3, f.Jira.Issues.Values.Count(issue => issue.ParentKey == "DFAI-1"));
        Assert.Equal(3, f.Jira.CreatedSubtasks.Count);
        Assert.StartsWith(TriageResult.MarkerFor(TriageDecision.Split), f.Plans.Plans["DFAI-1"].Plan);
    }

    [Fact]
    public async Task ApprovedSparringFindsASubtaskCreatedButNotRecorded()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => ThreeSparringSubtasks;
        f.Jira.FailCreateSubtaskAttempt = 2;
        await f.RunAsync();
        // Simulate a crash between creating the sub-task and recording its key: forget the key in the checkpoint.
        var recorded = f.Jira.CreatedSubtasks[0];
        var stored = f.Plans.Plans["DFAI-1"];
        f.Plans.Plans["DFAI-1"] = stored with { Plan = stored.Plan.Replace($"\"{recorded}\"", "null") };

        await f.Jira.RemoveLabelAsync("DFAI-1", "aiagent-failed", default);
        await f.RunAsync();

        Assert.Equal(3, f.Jira.Issues.Values.Count(issue => issue.ParentKey == "DFAI-1"));
        Assert.Single(f.Jira.Comments[recorded], comment => comment.Contains("Do A in a.cs."));
    }

    [Fact]
    public async Task ApprovedSparringNeverCreatesASecondSetAfterTheTaskChanged()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => ThreeSparringSubtasks;
        await f.RunAsync();
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { Description = "Changed." };

        await f.RunAsync();

        Assert.Equal(3, f.Jira.CreatedSubtasks.Count);
        Assert.Equal(["DFAI-1"], f.Runner.Sparred);
        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task ApprovedSparringWithoutValidSubtasksFails()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => "I have a question first.";

        await f.RunAsync();

        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);
        Assert.DoesNotContain(f.Jira.Issues.Values, issue => issue.ParentKey == "DFAI-1");
    }

    [Fact]
    public void SparringSubtaskPromptAsksForSelfContainedSubtasks()
    {
        var prompt = SparringPrompts.BuildSubtasksPrompt(SparringIssue("Selected") with
        {
            Conversation = [UserComment("Use Redis.")]
        });
        Assert.Contains("approved the plan", prompt);
        Assert.Contains("no open questions", prompt);
        Assert.Contains("\"split\"", prompt);
        Assert.Contains("Use Redis.", prompt);
    }

    [Fact]
    public void TechDiscussionRejectsAnEmptyReply() =>
        Assert.Throws<InvalidOperationException>(() => TechDiscussion.FormatReply("  "));

    [Fact]
    public async Task PlanningReleasesTheIssueClaimWhenDone()
    {
        var f = new Fixture("""{"decision":"small","plan":"Change file X."}""", true, Issue(), Issue("DFAI-2"));
        var claims = new TrackingClaimLock();

        await f.Capability.RunCycleAsync(new AgentContext(f.Context.Agent, ["DFAI"], claims), default);

        Assert.Contains("DFAI-1", claims.Acquired);
        Assert.Contains("DFAI-2", claims.Acquired);
        claims.AssertAllReleased();
    }

    [Fact]
    public async Task PlanningReleasesTheIssueClaimWhenPlanningFails()
    {
        var f = new Fixture("unused", true, Issue());
        var claims = new TrackingClaimLock();
        var failing = new PlanningCapability(
            () => Settings(), Labels, () => [new ManagerProject(5, "DFAI", Repo)], f.Plans, _ => f.Jira,
            new FakePlanningRunner(_ => throw new InvalidOperationException("runner failed")));

        try
        {
            await failing.RunCycleAsync(new AgentContext(f.Context.Agent, ["DFAI"], claims), default);
        }
        catch (InvalidOperationException)
        {
            // Whether the capability swallows or rethrows, the claim must be released.
        }

        claims.AssertAllReleased();
    }

    [Fact]
    public async Task PlainTextPlanIsStoredAsIs()
    {
        var f = new Fixture("Just do it.", true, Issue());
        await f.RunAsync();
        Assert.Equal("Just do it.", f.Plans.Plans["DFAI-1"].Plan);
        Assert.Contains("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task CurrentPlanIsReusedAndNotRegenerated()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true, Issue());
        await f.RunAsync();
        await f.RunAsync();
        Assert.Single(f.Runner.Planned);
        Assert.Single(f.Jira.Comments["DFAI-1"], c => c.StartsWith("Implementation plan"));
    }

    [Fact]
    public async Task ChangedRequirementsTriggerNewPlan()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true, Issue());
        await f.RunAsync();
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { Description = "Changed" };
        await f.RunAsync();
        Assert.Equal(2, f.Runner.Planned.Count);
        Assert.Equal(
            ManagerPlan.Fingerprint("Add feature", "Changed", new Uri(Repo)), f.Plans.Plans["DFAI-1"].RequirementsHash);
    }

    [Fact]
    public async Task PlanIsDiscardedWhenStatusChangesDuringPlanning()
    {
        var f = new Fixture("unused", true, Issue());
        var capability = new PlanningCapability(
            () => Settings(), Labels, () => [new ManagerProject(5, "DFAI", Repo)], f.Plans, _ => f.Jira,
            new FakePlanningRunner(issue =>
            {
                f.Jira.Issues[issue.Key] = f.Jira.Issues[issue.Key] with { StatusName = "In Progress" };
                return """{"decision":"small","plan":"P"}""";
            }));

        await capability.RunCycleAsync(f.Context, default);

        Assert.False(f.Plans.Plans.ContainsKey("DFAI-1"));
        Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task ClarifyPostsQuestionsAndLabelsWithoutHandoff()
    {
        var f = new Fixture("""{"decision":"clarify","questions":["Which db?"]}""", true, Issue());
        await f.RunAsync();
        var labels = f.Jira.Issues["DFAI-1"].Labels;
        Assert.Contains(PlanningConfiguration.DefaultClarificationLabel, labels);
        Assert.DoesNotContain("aiagent-analyzed", labels);
        Assert.Contains(f.Jira.Comments["DFAI-1"], c => c.Contains("1. Which db?"));
        Assert.StartsWith("[triage:clarify]", f.Plans.Plans["DFAI-1"].Plan);
        Assert.True(f.Plans.Plans["DFAI-1"].PostedToJira);
    }

    [Fact]
    public async Task AnalysisOnlyPostsAnalysisAndTransitions()
    {
        var f = new Fixture("""{"decision":"analysis_only","analysis":"It is fine."}""", true, Issue());
        await f.RunAsync();
        Assert.Contains("DFAI-1->CodeReview", f.Jira.Transitions);
        Assert.Contains(f.Jira.Comments["DFAI-1"], c => c.Contains("It is fine."));
        Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task NeedsApprovalHoldsUntilApprovedLabelThenHandsOff()
    {
        var f = new Fixture(
            """{"decision":"needs_approval","plan":"Alter schema.","riskAreas":["database"]}""", true, Issue());
        await f.RunAsync();
        var held = f.Jira.Issues["DFAI-1"].Labels;
        Assert.Contains(PlanningConfiguration.DefaultApprovalLabel, held);
        Assert.DoesNotContain("aiagent-analyzed", held);

        await f.Jira.AddLabelAsync("DFAI-1", PlanningConfiguration.DefaultApprovedLabel, default);
        await f.RunAsync();
        var released = f.Jira.Issues["DFAI-1"].Labels;
        Assert.Contains("aiagent-analyzed", released);
        Assert.DoesNotContain(PlanningConfiguration.DefaultApprovalLabel, released);
        Assert.DoesNotContain(PlanningConfiguration.DefaultApprovedLabel, released);
        Assert.DoesNotContain("[triage", f.Plans.Plans["DFAI-1"].Plan);
        Assert.Single(f.Runner.Planned);
    }

    [Fact]
    public async Task SmallNeedsApprovalWhenAutoApproveIsOff()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", false, Issue());
        await f.RunAsync();
        Assert.Contains(PlanningConfiguration.DefaultApprovalLabel, f.Jira.Issues["DFAI-1"].Labels);
        Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    private const string CreateTasksPlan = """
        {"decision":"create_tasks","plan":"Backlog for the reporting feature.","tasks":[
          {"title":"Report API","description":"Add the report endpoint","dependsOn":[]},
          {"title":"Report page","description":"Show the report","dependsOn":["Report API"]},
          {"title":"Report docs","description":"Document the report","dependsOn":[]}]}
        """;

    [Fact]
    public async Task CreateTasksCreatesTopLevelTasksInDependencyOrderAndMovesSourceToDone()
    {
        var f = new Fixture(CreateTasksPlan, true, Issue());
        await f.RunAsync();

        Assert.Equal(["Report API", "Report page", "Report docs"],
            f.Jira.CreatedTasks.Select(key => f.Jira.Issues[key].Summary));
        var (api, page, docs) = (f.Jira.CreatedTasks[0], f.Jira.CreatedTasks[1], f.Jira.CreatedTasks[2]);
        Assert.All(f.Jira.CreatedTasks, key =>
        {
            Assert.Null(f.Jira.Issues[key].ParentKey);
            Assert.StartsWith("DFAI-", key);
            Assert.Contains("Created by aiAgent from DFAI-1.", f.Jira.Issues[key].Description);
            Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues[key].Labels);
            Assert.False(f.Plans.Plans.ContainsKey(key));
        });
        Assert.Contains($"Depends on: {api}", f.Jira.Issues[page].Description);
        Assert.Equal([(api, page)], f.Jira.Links);
        Assert.Equal("Done", f.Jira.Issues["DFAI-1"].StatusName);
        Assert.Contains(f.Jira.Comments["DFAI-1"], comment =>
            comment.Contains("Backlog for the reporting feature.") &&
            comment.Contains($"{api} Report API") &&
            comment.Contains($"{page} Report page (after {api})") &&
            comment.Contains($"{docs} Report docs"));
        Assert.StartsWith("[triage:create_tasks]", f.Plans.Plans["DFAI-1"].Plan);
        Assert.True(f.Plans.Plans["DFAI-1"].PostedToJira);
        Assert.Equal(["DFAI-1"], f.Runner.Planned);
    }

    [Fact]
    public async Task CreateTasksResumesWithoutDuplicatesAfterFailure()
    {
        var f = new Fixture(CreateTasksPlan, true, Issue());
        f.Jira.FailCreateTaskAttempt = 2;
        await f.RunAsync();

        Assert.Single(f.Jira.CreatedTasks);
        Assert.Equal("Selected", f.Jira.Issues["DFAI-1"].StatusName);
        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);

        await f.Jira.RemoveLabelAsync("DFAI-1", "aiagent-failed", default);
        await f.RunAsync();

        Assert.Single(f.Runner.Planned);
        Assert.Equal(["Report API", "Report page", "Report docs"],
            f.Jira.CreatedTasks.Select(key => f.Jira.Issues[key].Summary));
        Assert.Contains($"Depends on: {f.Jira.CreatedTasks[0]}", f.Jira.Issues[f.Jira.CreatedTasks[1]].Description);
        Assert.Equal("Done", f.Jira.Issues["DFAI-1"].StatusName);
    }

    [Fact]
    public async Task CreateTasksRefusesToReplanWhenSourceChangedAfterCreatingTasks()
    {
        var f = new Fixture(CreateTasksPlan, true, Issue());
        f.Jira.FailCreateTaskAttempt = 2;
        await f.RunAsync();
        await f.Jira.RemoveLabelAsync("DFAI-1", "aiagent-failed", default);
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { Description = "Changed source description" };

        await f.RunAsync();

        Assert.Single(f.Runner.Planned);
        Assert.Single(f.Jira.CreatedTasks);
        Assert.StartsWith("[triage:create_tasks]", f.Plans.Plans["DFAI-1"].Plan);
        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public void CreateTasksTriageNeedsTasksAndRejectsCycles()
    {
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse("""{"decision":"create_tasks","tasks":[]}"""));
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse(
            """{"decision":"create_tasks","tasks":[{"title":"a","description":"d","dependsOn":["b"]},{"title":"b","description":"d","dependsOn":["a"]}]}"""));
        var result = TriageResult.Parse(CreateTasksPlan);
        Assert.Equal(TriageDecision.CreateTasks, result.Decision);
        Assert.Equal(3, result.Tasks.Count);
        Assert.Contains("\"create_tasks\"", PlanningPrompts.BuildTriagePrompt(Issue()));
    }

    private const string SplitPlan = """
        {"decision":"split","plan":"Overall.","subtasks":[
          {"title":"B","description":"second","dependsOn":["A"]},
          {"title":"A","description":"first","dependsOn":[]}]}
        """;

    [Fact]
    public async Task SplitIsProposedFirstThenSubtasksAreCreatedAfterApproval()
    {
        var f = new Fixture(SplitPlan, true, Issue());
        await f.RunAsync();
        Assert.Single(f.Jira.Issues);
        Assert.StartsWith("[triage:split_proposal]", f.Plans.Plans["DFAI-1"].Plan);
        Assert.Contains(PlanningConfiguration.DefaultApprovalLabel, f.Jira.Issues["DFAI-1"].Labels);

        await f.Jira.AddLabelAsync("DFAI-1", PlanningConfiguration.DefaultApprovedLabel, default);
        await f.RunAsync();

        var subtasks = f.Jira.Issues.Values.Where(i => i.ParentKey == "DFAI-1").ToList();
        Assert.Equal(2, subtasks.Count);
        Assert.StartsWith("[triage:split]", f.Plans.Plans["DFAI-1"].Plan);
        Assert.Equal(f.Plans.Plans["DFAI-1"].RequirementsHash, Fingerprint(f.Jira.Issues["DFAI-1"]));
        var a = subtasks.Single(i => i.Summary == "A");
        var b = subtasks.Single(i => i.Summary == "B");
        Assert.True(f.Plans.Plans.ContainsKey(a.Key) && f.Plans.Plans.ContainsKey(b.Key));
        Assert.Contains("aiagent-analyzed", f.Jira.Issues[a.Key].Labels);
        Assert.DoesNotContain("aiagent-analyzed", f.Jira.Issues[b.Key].Labels);
        Assert.StartsWith("[triage:dependency_hold]", f.Plans.Plans[b.Key].Plan);
        Assert.Contains("aiagent/parent/DFAI-1", a.Description);
    }

    [Fact]
    public async Task SmallWithAutoApproveIsNotHumanGated()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true, Issue());
        await f.RunAsync();
        Assert.False(f.Plans.IsHumanGated("DFAI-1"));
    }

    [Fact]
    public async Task NeedsApprovalIsHumanGatedAndStaysGatedAfterHandoffAndReplanning()
    {
        var f = new Fixture(
            """{"decision":"needs_approval","plan":"Alter schema.","riskAreas":["database"]}""", true, Issue());
        await f.RunAsync();
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));

        await f.Jira.AddLabelAsync("DFAI-1", PlanningConfiguration.DefaultApprovedLabel, default);
        await f.RunAsync();
        Assert.DoesNotContain(PlanningConfiguration.DefaultApprovalLabel, f.Jira.Issues["DFAI-1"].Labels);
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));

        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { Description = "Changed" };
        await f.RunAsync();
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));
    }

    [Fact]
    public async Task HeldSmallPlanIsHumanGated()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", false, Issue());
        await f.RunAsync();
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));
    }

    [Fact]
    public async Task ClarifyIsHumanGatedEvenAfterRetriageToSmall()
    {
        var f = new Fixture("""{"decision":"clarify","questions":["Which db?"]}""", true, Issue());
        await f.RunAsync();
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));

        f.Runner.Respond = _ => """{"decision":"small","plan":"P"}""";
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with
        {
            Description = "Answered", Labels = []
        };
        await f.RunAsync();
        Assert.Contains("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));
    }

    [Fact]
    public async Task AnsweredClarificationIsPlannedAgainWithTheConversation()
    {
        var f = new Fixture("""{"decision":"clarify","questions":["Which db?"]}""", true, Issue());
        await f.RunAsync();
        Assert.Single(f.Runner.Planned);

        // Still waiting: the clarification flag is set, nothing is planned.
        await f.RunAsync();
        Assert.Single(f.Runner.Planned);

        // The dashboard removes the flag when a person answers; the description stays the same.
        var answer = new TaskComment(2, 1, "alice", "Use MariaDB", DateTime.UtcNow, false) { AuthorType = TaskCommentAuthor.User };
        f.Jira.Conversations["DFAI-1"] = [answer];
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { Labels = [] };
        IReadOnlyList<TaskComment>? seen = null;
        f.Runner.Respond = issue =>
        {
            seen = issue.Conversation;
            return """{"decision":"small","plan":"P"}""";
        };
        await f.RunAsync();

        Assert.Equal(2, f.Runner.Planned.Count);
        Assert.Equal([answer], seen);
        Assert.Contains("aiagent-analyzed", f.Jira.Issues["DFAI-1"].Labels);
    }

    [Fact]
    public async Task SplitAndItsSubtasksAreHumanGated()
    {
        var f = new Fixture(SplitPlan, true, Issue());
        await f.RunAsync();
        Assert.True(f.Plans.IsHumanGated("DFAI-1"));

        await f.Jira.AddLabelAsync("DFAI-1", PlanningConfiguration.DefaultApprovedLabel, default);
        await f.RunAsync();
        foreach (var subtask in f.Jira.Issues.Values.Where(i => i.ParentKey == "DFAI-1"))
        {
            Assert.True(f.Plans.IsHumanGated(subtask.Key));
            Assert.Equal("split-parent", f.Plans.Gated[subtask.Key]);
        }
    }

    private static async Task<Fixture> SplitFixtureAsync()
    {
        var f = new Fixture(SplitPlan, true, Issue());
        await f.RunAsync();
        await f.Jira.AddLabelAsync("DFAI-1", PlanningConfiguration.DefaultApprovedLabel, default);
        await f.RunAsync();
        return f;
    }

    private static void SetSubtasks(Fixture f, params string[] statuses)
    {
        var keys = f.Jira.Issues.Values.Where(i => i.ParentKey == "DFAI-1").Select(i => i.Key).ToList();
        for (var i = 0; i < keys.Count; i++)
        {
            f.Jira.Issues[keys[i]] = f.Jira.Issues[keys[i]] with { StatusName = statuses[i] };
        }
    }

    [Fact]
    public async Task ParentMovesToInReviewWhenAllSubtasksAreDoneAndOnlyOnce()
    {
        var f = await SplitFixtureAsync();
        SetSubtasks(f, "Done", "Done");
        await f.RunAsync();
        Assert.Equal(TaskFlowSteps.InReview, f.Jira.Issues["DFAI-1"].StatusName);
        Assert.Single(f.Jira.Transitions, t => t == "DFAI-1->InReview");

        // Keep the InReview parent in the search results so the release path sees it again.
        f.Jira.AlwaysReturned.Add("DFAI-1");
        await f.RunAsync();
        Assert.Single(f.Jira.Transitions, t => t == "DFAI-1->InReview");
    }

    [Fact]
    public async Task ParentStaysWhenASubtaskIsNotDone()
    {
        var f = await SplitFixtureAsync();
        SetSubtasks(f, "Done", "Selected");
        await f.RunAsync();
        Assert.DoesNotContain("DFAI-1->InReview", f.Jira.Transitions);
    }

    [Fact]
    public async Task ParentStaysWhenADoneSubtaskHasFailed()
    {
        var f = await SplitFixtureAsync();
        SetSubtasks(f, "Done", "Done");
        var child = f.Jira.Issues.Values.First(i => i.ParentKey == "DFAI-1");
        await f.Jira.AddLabelAsync(child.Key, "aiagent-failed", default);

        await f.RunAsync();

        Assert.DoesNotContain("DFAI-1->InReview", f.Jira.Transitions);
        Assert.DoesNotContain(f.Jira.Comments.GetValueOrDefault("DFAI-1", []), c => c.Contains("parent-to-default pull request"));
    }

    [Fact]
    public async Task SparringParentStaysWhenADoneSubtaskHasFailed()
    {
        var f = new Fixture(SmallPlan, true, SparringIssue("Selected", SparringFlags.Approved));
        f.Runner.SparringSubtasks = _ => ThreeSparringSubtasks;
        await f.RunAsync();
        SetSubtasks(f, "Done", "Done", "Done");
        var child = f.Jira.Issues.Values.First(i => i.ParentKey == "DFAI-1");
        await f.Jira.AddLabelAsync(child.Key, "aiagent-failed", default);

        await f.RunAsync();

        Assert.DoesNotContain("DFAI-1->InReview", f.Jira.Transitions);
        Assert.DoesNotContain("https://github.com/o/r/pull/1", f.Plans.Plans["DFAI-1"].Plan);
    }

    [Fact]
    public async Task ParentAlreadyDoneIsNotMovedToInReview()
    {
        var f = await SplitFixtureAsync();
        SetSubtasks(f, "Done", "Done");
        f.Jira.Issues["DFAI-1"] = f.Jira.Issues["DFAI-1"] with { StatusName = "Done" };
        // Keep the Done parent in the search results so the release path sees it and the guard is exercised.
        f.Jira.AlwaysReturned.Add("DFAI-1");
        await f.RunAsync();
        Assert.DoesNotContain("DFAI-1->InReview", f.Jira.Transitions);
        Assert.Equal("Done", f.Jira.Issues["DFAI-1"].StatusName);
    }

    [Fact]
    public async Task ParentStaysWhenParentPullRequestCreationFails()
    {
        var f = await SplitFixtureAsync();
        SetSubtasks(f, "Done", "Done");
        f.Runner.FailParentPullRequest = true;
        await f.RunAsync();
        Assert.DoesNotContain("DFAI-1->InReview", f.Jira.Transitions);
        Assert.Equal("Selected", f.Jira.Issues["DFAI-1"].StatusName);
    }

    [Fact]
    public async Task ExistingBuilderOrFailureLabelsAreNotPlanned()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true,
            Issue("DFAI-1", "aiagent-picked"), Issue("DFAI-2", "aiagent-failed"));
        await f.RunAsync();
        Assert.Empty(f.Runner.Planned);
        Assert.Empty(f.Plans.Plans);
    }

    [Fact]
    public async Task FailureLabelsIssueAndPostsCommentWhenPlanningThrows()
    {
        var f = new Fixture("""{"decision":"split","plan":"x","subtasks":[]}""", true, Issue());
        await f.RunAsync();
        Assert.Contains("aiagent-failed", f.Jira.Issues["DFAI-1"].Labels);
        Assert.Contains(f.Jira.Comments["DFAI-1"], c => c.Contains("could not complete planning"));
        Assert.Empty(f.Plans.Plans);
    }

    [Fact]
    public async Task OnlyProjectsOfTheAgentAreQueriedAndQueryExcludesOwnedIssues()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true, Issue());
        await f.RunAsync();
        var query = f.Jira.Queries.First(q => q.Order == TaskOrder.PriorityThenCreated);
        Assert.Equal(["DFAI"], query.ProjectKeys);
        Assert.Equal([TaskFlowSteps.Selected], query.Steps);
        Assert.True(query.ExcludeEpics);
        Assert.Contains("aiagent-failed", query.ExcludedFlags);
        Assert.Contains("aiagent-picked", query.ExcludedFlags);
        Assert.Contains("aiagent-ignored", query.ExcludedFlags);
        Assert.DoesNotContain(f.Jira.Queries, q => q.ProjectKeys.Contains("OTHER"));
    }

    [Fact]
    public async Task IssuesClaimedByAnotherAgentAreSkipped()
    {
        var f = new Fixture("""{"decision":"small","plan":"P"}""", true, Issue());
        var context = new AgentContext(f.Context.Agent, ["DFAI"], new NoLock());
        await f.Capability.RunCycleAsync(context, default);
        Assert.Empty(f.Runner.Planned);
    }

    [Fact]
    public void KindIsPlanning() =>
        Assert.Equal(AgentCapabilityKind.Planning, new Fixture("x").Capability.Kind);

    [Theory]
    [InlineData("clarify", """{"decision":"clarify","questions":["q"]}""")]
    [InlineData("analysis_only", """{"decision":"analysis_only","analysis":"a"}""")]
    [InlineData("small", """{"decision":"small","plan":"p"}""")]
    [InlineData("needs_approval", """{"decision":"needs_approval","plan":"p"}""")]
    [InlineData("split", """{"decision":"split","plan":"p","subtasks":[{"title":"t","description":"d"}]}""")]
    public void TriageParsesAllFiveDecisions(string name, string json)
    {
        Assert.True(TriageResult.TryParse("```json\n" + json + "\n```", out var result));
        Assert.Equal($"[triage:{name}]", TriageResult.MarkerFor(result!.Decision));
    }

    [Fact]
    public void TriageRejectsCyclesDuplicatesAndTooManySubtasks()
    {
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse(
            """{"decision":"split","plan":"p","subtasks":[{"title":"a","description":"d","dependsOn":["b"]},{"title":"b","description":"d","dependsOn":["a"]}]}"""));
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse(
            """{"decision":"split","plan":"p","subtasks":[{"title":"a","description":"d"},{"title":"A","description":"d"}]}"""));
        var many = string.Join(",", Enumerable.Range(0, 11).Select(i => $$"""{"title":"t{{i}}","description":"d"}"""));
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse(
            $$"""{"decision":"split","plan":"p","subtasks":[{{many}}]}"""));
        Assert.Throws<InvalidDataException>(() => TriageResult.Parse("""{"decision":"nope"}"""));
    }

    [Fact]
    public void ExecutionOrderPutsDependenciesFirst()
    {
        var result = TriageResult.Parse(
            """{"decision":"split","plan":"p","subtasks":[{"title":"b","description":"d","dependsOn":["a"]},{"title":"a","description":"d"}]}""");
        Assert.Equal([1, 0], result.ExecutionOrder());
    }
}
