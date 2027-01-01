using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Tasks;
using AiTeam.Configuration;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class TaskActionEndpointsTests
{
    private static readonly ApprovalLabels Labels = new("aiagent-awaiting-approval", "aiagent-approved");
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "Test"));

    private sealed class FixedLabels : IApprovalLabelSource
    {
        public ApprovalLabels Get() => Labels;
    }

    private static (InMemoryTaskStore Store, IActiveAiTaskService Tasks) Setup()
    {
        var store = new InMemoryTaskStore();
        return (store, new ActiveAiTaskService(store, new IntegrationSettings(), () => ["DFAI"]));
    }

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class SnapshotTasks(ActiveAiTask snapshot) : IActiveAiTaskService
    {
        public Task<ActiveAiTask?> FindAsync(string key, CancellationToken cancellationToken) => Task.FromResult<ActiveAiTask?>(snapshot);
        public Task<IReadOnlyList<ActiveAiTask>> GetActiveAsync(CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null) => throw new NotSupportedException();
        public Task<int> CountActiveAsync(CancellationToken cancellationToken, IReadOnlyCollection<string>? excludedProjects = null) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Comments_are_added_with_the_user_as_author_and_the_latest_are_listed()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(201, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new(" hi "), None)));
        Assert.Equal(400, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new(" "), None)));
        Assert.Equal(404, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "OTH-1", new("x"), None)));

        var comment = Assert.Single(store.GetComments("DFAI-1"));
        Assert.Equal(("alice", "hi", TaskCommentAuthor.User), (comment.Author, comment.Body, comment.AuthorType));
        Assert.Equal(200, Status(await TaskActionEndpoints.GetComments(store, tasks, "DFAI-1", None)));
    }

    [Fact]
    public async Task Conversation_lists_all_comments_oldest_first_with_author_type_and_reply()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        var question = store.AddComment("DFAI-1", "Planner Pia", "Which database?");
        await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("MariaDB", question), None);

        var result = await TaskActionEndpoints.GetConversation(store, tasks, "DFAI-1", None);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var items = json.EnumerateArray().ToList();
        Assert.Equal(["Planner Pia", "alice"], items.Select(i => i.GetProperty("author").GetString()));
        Assert.Equal(["Agent", "User"], items.Select(i => i.GetProperty("authorType").GetString()));
        Assert.Equal(question, items[1].GetProperty("replyToId").GetInt64());
        Assert.Equal(404, Status(await TaskActionEndpoints.GetConversation(store, tasks, "OTH-1", None)));
    }

    [Fact]
    public async Task Reply_must_target_a_comment_of_the_same_task()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        var other = store.AddComment("DFAI-2", "agent", "elsewhere");

        Assert.Equal(400, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("x", other), None)));
        Assert.Empty(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Answer_to_a_clarification_removes_the_flag_so_the_agent_continues()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected, Labels.ClarificationLabel, "aiagent-planned");
        store.Add("DFAI-2", TaskFlowSteps.Selected, "aiagent-planned");

        var answer = await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("Use MariaDB"), None);
        var plain = await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-2", new("Note"), None);

        Assert.Equal("True", ((IValueHttpResult)answer).Value!.GetType().GetProperty("resumed")!.GetValue(((IValueHttpResult)answer).Value)!.ToString());
        Assert.DoesNotContain(Labels.ClarificationLabel, store.Find("DFAI-1")!.Flags);
        Assert.Contains("aiagent-planned", store.Find("DFAI-1")!.Flags);
        Assert.Equal("False", ((IValueHttpResult)plain).Value!.GetType().GetProperty("resumed")!.GetValue(((IValueHttpResult)plain).Value)!.ToString());
    }

    [Fact]
    public async Task Tech_discussion_comment_keeps_step_and_clarification_and_flags_the_tech_lead()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected, Labels.ClarificationLabel);

        var result = await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("Why?", null, "tech_discussion"), None);

        Assert.Equal(201, Status(result));
        var value = ((IValueHttpResult)result).Value!;
        Assert.Equal("False", value.GetType().GetProperty("resumed")!.GetValue(value)!.ToString());
        var task = store.Find("DFAI-1")!;
        Assert.Contains(TaskActionEndpoints.TechDiscussionFlag, task.Flags);
        Assert.Contains(Labels.ClarificationLabel, task.Flags);
        Assert.Single(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Quick_task_mode_is_the_default_and_does_not_flag_the_tech_lead()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected, Labels.ClarificationLabel);
        store.Add("DFAI-2", TaskFlowSteps.Selected);

        Assert.Equal(201, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("a", null, "quick_task"), None)));
        Assert.Equal(201, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-2", new("b"), None)));

        Assert.DoesNotContain(Labels.ClarificationLabel, store.Find("DFAI-1")!.Flags);
        Assert.DoesNotContain(TaskActionEndpoints.TechDiscussionFlag, store.Find("DFAI-1")!.Flags);
        Assert.DoesNotContain(TaskActionEndpoints.TechDiscussionFlag, store.Find("DFAI-2")!.Flags);
    }

    [Fact]
    public async Task Create_tasks_flags_the_task_and_comments_once()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.AddComment("DFAI-1", "alice", "Please split this into tasks", TaskCommentAuthor.User);

        Assert.Equal(200, Status(await TaskActionEndpoints.CreateTasks(store, tasks, "DFAI-1", None)));
        Assert.Equal(409, Status(await TaskActionEndpoints.CreateTasks(store, tasks, "DFAI-1", None)));

        Assert.Contains(TaskActionEndpoints.CreateTasksFlag, store.Find("DFAI-1")!.Flags);
        Assert.Single(store.GetComments("DFAI-1"), c => c.Body == TaskActionEndpoints.CreateTasksCommentText);
    }

    [Fact]
    public async Task Create_tasks_needs_a_discussion_and_a_known_task()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(409, Status(await TaskActionEndpoints.CreateTasks(store, tasks, "DFAI-1", None)));
        Assert.DoesNotContain(TaskActionEndpoints.CreateTasksFlag, store.Find("DFAI-1")!.Flags);
        Assert.Equal(404, Status(await TaskActionEndpoints.CreateTasks(store, tasks, "OTH-1", None)));
        Assert.Equal(400, Status(await TaskActionEndpoints.CreateTasks(store, tasks, "bad key", None)));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("tech")]
    public async Task Invalid_mode_is_rejected_without_adding_a_comment(string mode)
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(400, Status(await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("x", null, mode), None)));
        Assert.Empty(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Dashboard_notes_are_system_comments()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);

        await TaskActionEndpoints.Move(store, tasks, User, "DFAI-1", new("Done"), None);

        Assert.Equal(TaskCommentAuthor.System, store.GetComments("DFAI-1").Single().AuthorType);
    }

    [Fact]
    public async Task Edit_updates_summary_and_description()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(200, Status(await TaskActionEndpoints.Edit(store, tasks, "DFAI-1", new(" New ", " Body "), None)));
        Assert.Equal(("New", "Body"), (store.Find("DFAI-1")!.Title, store.Find("DFAI-1")!.Description));
        Assert.Equal(400, Status(await TaskActionEndpoints.Edit(store, tasks, "DFAI-1", new("two\nlines", ""), None)));
    }

    [Fact]
    public async Task Move_accepts_step_key_or_name_and_logs_a_comment()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);

        Assert.Equal(200, Status(await TaskActionEndpoints.Move(store, tasks, User, "DFAI-1", new("In Progress"), None)));
        Assert.Equal(TaskFlowSteps.InProgress, store.Find("DFAI-1")!.StepKey);
        Assert.Contains("Backlog to In Progress", store.GetComments("DFAI-1").Single().Body);

        Assert.Equal(200, Status(await TaskActionEndpoints.Move(store, tasks, User, "DFAI-1", new("Done"), None)));
        Assert.Equal(TaskFlowSteps.Done, store.Find("DFAI-1")!.StepKey);
        Assert.Equal(400, Status(await TaskActionEndpoints.Move(store, tasks, User, "DFAI-1", new("Nowhere"), None)));
        Assert.Equal(400, Status(await TaskActionEndpoints.Move(store, tasks, User, "DFAI-1", new(null), None)));
    }

    [Fact]
    public async Task Flags_can_be_set_and_removed()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(200, Status(await TaskActionEndpoints.AddFlag(store, tasks, "DFAI-1", "custom-flag", None)));
        Assert.Contains("custom-flag", store.Find("DFAI-1")!.Flags);
        Assert.Equal(200, Status(await TaskActionEndpoints.RemoveFlag(store, tasks, "DFAI-1", "custom-flag", None)));
        Assert.DoesNotContain("custom-flag", store.Find("DFAI-1")!.Flags);
        Assert.Equal(400, Status(await TaskActionEndpoints.AddFlag(store, tasks, "DFAI-1", "bad flag", None)));
    }

    [Fact]
    public async Task Approve_needs_the_approval_flag()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.InProgress, Labels.ApprovalLabel);

        Assert.Equal(409, Status(await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None)));
        Assert.Equal(200, Status(await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-2", None)));
        Assert.Contains(Labels.ApprovedLabel, store.Find("DFAI-2")!.Flags);
        Assert.Equal(TaskActionEndpoints.ApproveCommentText, store.GetComments("DFAI-2").Single().Body);
        Assert.Empty(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Approve_is_available_for_a_task_with_the_approval_label_and_not_the_approved_label()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected, "aiagent-awaiting-approval");
        Assert.DoesNotContain("aiagent-approved", store.Find("DFAI-1")!.Flags);

        Assert.Equal(200, Status(await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None)));

        Assert.Contains("aiagent-approved", store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task Merge_needs_ready_to_merge_without_failure()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.InReview, Labels.ReadyToMergeLabel);
        store.Add("DFAI-2", TaskFlowSteps.InReview, Labels.ReadyToMergeLabel, Labels.FailureLabel);

        Assert.Equal(200, Status(await TaskActionEndpoints.Merge(store, tasks, new FixedLabels(), "DFAI-1", None)));
        Assert.Contains(Labels.MergeRequestedLabel, store.Find("DFAI-1")!.Flags);
        Assert.Equal(TaskActionEndpoints.MergeCommentText, store.GetComments("DFAI-1").Single().Body);
        Assert.Equal(409, Status(await TaskActionEndpoints.Merge(store, tasks, new FixedLabels(), "DFAI-2", None)));
        Assert.Empty(store.GetComments("DFAI-2"));
    }

    [Fact]
    public async Task Retry_clears_all_flags_of_a_failed_task()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.InProgress, Labels.FailureLabel, "aiagent-picked");
        store.Add("DFAI-2");

        Assert.Equal(200, Status(await TaskActionEndpoints.Retry(store, tasks, new FixedLabels(), "DFAI-1", None)));
        Assert.Empty(store.Find("DFAI-1")!.Flags);
        Assert.Equal(TaskActionEndpoints.RetryCommentText, store.GetComments("DFAI-1").Single().Body);
        Assert.Equal(409, Status(await TaskActionEndpoints.Retry(store, tasks, new FixedLabels(), "DFAI-2", None)));
    }

    [Fact]
    public async Task WontFix_flags_and_closes_and_Close_needs_a_failed_task()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.InProgress, Labels.FailureLabel);

        Assert.Equal(200, Status(await TaskActionEndpoints.WontFix(store, tasks, "DFAI-1", None)));
        Assert.Equal(TaskFlowSteps.Done, store.Find("DFAI-1")!.StepKey);
        Assert.Contains(TaskActionEndpoints.WontFixLabel, store.Find("DFAI-1")!.Flags);

        Assert.Equal(409, Status(await TaskActionEndpoints.Close(store, tasks, new FixedLabels(), "DFAI-1", None)));
        Assert.Equal(200, Status(await TaskActionEndpoints.Close(store, tasks, new FixedLabels(), "DFAI-2", None)));
        Assert.Equal(TaskFlowSteps.Done, store.Find("DFAI-2")!.StepKey);
        Assert.DoesNotContain(TaskActionEndpoints.WontFixLabel, store.Find("DFAI-2")!.Flags);
    }

    [Fact]
    public async Task Sparring_comment_is_always_a_discussion_and_withdraws_the_ready_state()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);

        var result = await TaskActionEndpoints.AddComment(store, tasks, new FixedLabels(), User, "DFAI-1", new("One more thing", null, "quick_task"), None);

        Assert.Equal(201, Status(result));
        var task = store.Find("DFAI-1")!;
        Assert.Contains(SparringFlags.TechDiscussion, task.Flags);
        Assert.DoesNotContain(SparringFlags.Ready, task.Flags);
    }

    private static (InMemoryTaskStore Store, IActiveAiTaskService Tasks) QueueSetup()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected, Labels.ApprovalLabel, SparringFlags.Sparring, SparringFlags.Ready);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Add("DFAI-3", TaskFlowSteps.InProgress);
        store.Add("OTH-1", TaskFlowSteps.InProgress);
        return (store, tasks);
    }

    private static string Json(IResult result)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        http.Response.Body = new MemoryStream();
        result.ExecuteAsync(http).GetAwaiter().GetResult();
        http.Response.Body.Position = 0;
        return new StreamReader(http.Response.Body).ReadToEnd();
    }

    [Fact]
    public async Task Approval_conflicts_lists_running_tasks_of_the_project()
    {
        var (store, tasks) = QueueSetup();

        var result = await TaskActionEndpoints.GetApprovalConflicts(store, tasks, "DFAI-1", None);

        Assert.Equal(200, Status(result));
        using var doc = JsonDocument.Parse(Json(result));
        Assert.Equal("DFAI-1", doc.RootElement.GetProperty("key").GetString());
        var keys = doc.RootElement.GetProperty("running").EnumerateArray().Select(e => e.GetProperty("key").GetString()).ToList();
        Assert.Equal(["DFAI-2", "DFAI-3"], keys);
        Assert.Equal(400, Status(await TaskActionEndpoints.GetApprovalConflicts(store, tasks, "bad key", None)));
        Assert.Equal(404, Status(await TaskActionEndpoints.GetApprovalConflicts(store, tasks, "DFAI-99", None)));
    }

    [Fact]
    public async Task Approve_queue_mode_links_every_running_task_and_comments()
    {
        var (store, tasks) = QueueSetup();

        var result = await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None, new("queue"));

        Assert.Equal(200, Status(result));
        var json = Json(result);
        Assert.Contains("\"mode\":\"queue\"", json);
        Assert.Contains("\"queuedBehind\":[\"DFAI-2\",\"DFAI-3\"]", json);
        Assert.Contains(Labels.ApprovedLabel, store.Find("DFAI-1")!.Flags);
        Assert.Equal(["DFAI-2", "DFAI-3"], store.Find("DFAI-1")!.Blockers.Select(b => b.Key).Order());
        Assert.Contains(store.GetComments("DFAI-1"), c => c.Body == "Queued behind DFAI-2, DFAI-3 until they are done." && c.AuthorType == TaskCommentAuthor.System);
    }

    [Fact]
    public async Task Approve_run_mode_and_missing_body_create_no_links()
    {
        var (store, tasks) = QueueSetup();
        store.Add("DFAI-4", TaskFlowSteps.Selected, Labels.ApprovalLabel);

        Assert.Equal(200, Status(await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None, new("run"))));
        var result = await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-4", None, new((string?)null));

        Assert.Equal(200, Status(result));
        Assert.Contains("\"queuedBehind\":[]", Json(result));
        Assert.Empty(store.Find("DFAI-1")!.Blockers);
        Assert.Empty(store.Find("DFAI-4")!.Blockers);
    }

    [Fact]
    public async Task Approve_rejects_an_invalid_mode()
    {
        var (store, tasks) = QueueSetup();

        Assert.Equal(400, Status(await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None, new("later"))));
        Assert.Equal(400, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None, new(""))));
        Assert.DoesNotContain(Labels.ApprovedLabel, store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task Approve_queue_mode_reports_cycle_skips_and_does_not_duplicate_links()
    {
        var (store, tasks) = QueueSetup();
        Assert.True(store.Link("DFAI-1", "DFAI-3"));

        var result = await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None, new("queue"));
        await TaskActionEndpoints.Approve(store, tasks, new FixedLabels(), "DFAI-1", None, new("queue"));

        var json = Json(result);
        Assert.Contains("\"queuedBehind\":[\"DFAI-2\"]", json);
        Assert.Contains("\"skipped\":[\"DFAI-3\"]", json);
        Assert.Contains(store.GetComments("DFAI-1"), c => c.Body == "Queued behind DFAI-2 until they are done. Skipped (would create a cycle): DFAI-3.");
        Assert.Single(store.Find("DFAI-1")!.Blockers);
    }

    [Fact]
    public async Task Approve_plan_queue_mode_links_running_tasks_and_comments()
    {
        var (store, tasks) = QueueSetup();

        var result = await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None, new("queue"));

        Assert.Equal(200, Status(result));
        Assert.Contains("\"queuedBehind\":[\"DFAI-2\",\"DFAI-3\"]", Json(result));
        Assert.Equal(2, store.Find("DFAI-1")!.Blockers.Count);
        Assert.Contains(store.GetComments("DFAI-1"), c => c.Body == "Queued behind DFAI-2, DFAI-3 until they are done.");
        Assert.Contains(SparringFlags.Approved, store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task Approve_plan_run_mode_creates_no_links_and_queue_without_running_tasks_acts_like_run()
    {
        var (store, tasks) = QueueSetup();
        store.Add("SOLO-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);
        var solo = new ActiveAiTaskService(store, new IntegrationSettings(), () => ["SOLO"]);

        Assert.Equal(200, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None, new("run"))));
        Assert.Empty(store.Find("DFAI-1")!.Blockers);
        Assert.Equal(200, Status(await TaskActionEndpoints.ApprovePlan(store, solo, User, "SOLO-1", None, new("queue"))));
        Assert.Empty(store.Find("SOLO-1")!.Blockers);
        Assert.Single(store.GetComments("SOLO-1"));
    }

    [Fact]
    public async Task Approve_plan_queue_mode_removes_links_when_the_approval_loses_a_race()
    {
        var (store, tasks) = QueueSetup();
        var snapshot = await tasks.FindAsync("DFAI-1", None);
        store.AddFlag("DFAI-1", SparringFlags.TechDiscussion);

        var result = await TaskActionEndpoints.ApprovePlan(store, new SnapshotTasks(snapshot!), User, "DFAI-1", None, new("queue"));

        Assert.Equal(409, Status(result));
        Assert.Empty(store.Find("DFAI-1")!.Blockers);
    }

    [Fact]
    public async Task Approve_plan_moves_a_ready_sparring_task_to_selected_once()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);

        Assert.Equal(200, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None)));
        Assert.Equal(409, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None)));

        var task = store.Find("DFAI-1")!;
        Assert.Contains(SparringFlags.Approved, task.Flags);
        Assert.Equal(TaskFlowSteps.Selected, task.StepKey);
        var comment = Assert.Single(store.GetComments("DFAI-1"));
        Assert.Equal(TaskActionEndpoints.ApprovePlanCommentText, comment.Body);
        Assert.Equal(TaskCommentAuthor.System, comment.AuthorType);
    }

    [Fact]
    public async Task Approve_plan_needs_a_sparring_task_without_open_questions()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Selected);
        store.Add("DFAI-2", TaskFlowSteps.Backlog, SparringFlags.Sparring);
        store.Add("DFAI-3", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready, SparringFlags.TechDiscussion);

        Assert.Equal(409, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-1", None)));
        Assert.Equal(409, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-2", None)));
        Assert.Equal(409, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "DFAI-3", None)));
        Assert.Equal(404, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "OTH-1", None)));
        Assert.Equal(400, Status(await TaskActionEndpoints.ApprovePlan(store, tasks, User, "bad key", None)));
        Assert.All(new[] { "DFAI-2", "DFAI-3" }, key => Assert.DoesNotContain(SparringFlags.Approved, store.Find(key)!.Flags));
    }

    [Fact]
    public async Task Sparring_comment_is_rejected_after_approval_even_with_a_stale_snapshot()
    {
        var (store, _) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);
        var snapshot = new SnapshotTasks(new ActiveAiTask("DFAI-1", "s", "Backlog", "d", [SparringFlags.Sparring, SparringFlags.Ready]));
        Assert.True(store.ApproveSparringPlan("DFAI-1", "alice", "approved"));

        var result = await TaskActionEndpoints.AddComment(store, snapshot, new FixedLabels(), User, "DFAI-1", new("Too late"), None);

        Assert.Equal(409, Status(result));
        Assert.Single(store.GetComments("DFAI-1"));
        Assert.DoesNotContain(SparringFlags.TechDiscussion, store.Find("DFAI-1")!.Flags);
    }

    [Fact]
    public async Task Approve_plan_rechecks_ready_state_after_a_comment_with_a_stale_snapshot()
    {
        var (store, _) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);
        var snapshot = new SnapshotTasks(new ActiveAiTask("DFAI-1", "s", "Backlog", "d", [SparringFlags.Sparring, SparringFlags.Ready]));
        Assert.NotNull(store.AddSparringComment("DFAI-1", "alice", "One more question"));

        var result = await TaskActionEndpoints.ApprovePlan(store, snapshot, User, "DFAI-1", None);

        Assert.Equal(409, Status(result));
        var task = store.Find("DFAI-1")!;
        Assert.Contains(SparringFlags.TechDiscussion, task.Flags);
        Assert.DoesNotContain(SparringFlags.Approved, task.Flags);
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
        Assert.Single(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Concurrent_sparring_comment_and_approval_cannot_both_succeed()
    {
        var (store, _) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog, SparringFlags.Sparring, SparringFlags.Ready);
        using var start = new ManualResetEventSlim();
        var comment = Task.Run(() => { start.Wait(); return store.AddSparringComment("DFAI-1", "alice", "question"); });
        var approval = Task.Run(() => { start.Wait(); return store.ApproveSparringPlan("DFAI-1", "alice", "approved"); });
        start.Set();

        var commentId = await comment;
        var approved = await approval;
        Assert.NotEqual(commentId is not null, approved);
        Assert.Single(store.GetComments("DFAI-1"));
    }

    [Fact]
    public async Task Start_moves_a_backlog_task_to_selected()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);

        Assert.Equal(200, Status(await TaskActionEndpoints.Start(store, tasks, "DFAI-1", None)));
        Assert.Equal(TaskFlowSteps.Selected, store.Find("DFAI-1")!.StepKey);
        Assert.Equal(TaskActionEndpoints.StartCommentText, store.GetComments("DFAI-1").Single().Body);
        Assert.Equal(409, Status(await TaskActionEndpoints.Start(store, tasks, "DFAI-2", None)));
        Assert.Empty(store.GetComments("DFAI-2"));
        Assert.Equal(400, Status(await TaskActionEndpoints.Start(store, tasks, "bad key", None)));
    }

    [Fact]
    public async Task Http_reads_are_public_and_writes_need_a_login()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ITaskStore>(store);
        builder.Services.AddSingleton(new IntegrationSettings());
        builder.Services.AddSingleton(tasks);
        builder.Services.AddSingleton<IApprovalLabelSource>(new FixedLabels());
        builder.Services.AddSingleton<IAgentDefinitionRepository>(AgentTaskEndpointsTests.Projects);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        TaskActionEndpoints.Map(app);
        await app.StartAsync();
        await using var _ = app;
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var config = await client.GetFromJsonAsync<JsonElement>("/api/tasks/config");
        Assert.Equal("DFAI", config.GetProperty("projectKey").GetString());
        Assert.Contains(config.GetProperty("steps").EnumerateArray(), s => s.GetProperty("key").GetString() == "InReview");
        Assert.Equal(JsonValueKind.Null, config.GetProperty("jiraBaseUrl").ValueKind);

        var anonymous = await client.PostAsJsonAsync("/api/tasks/DFAI-1/move", new { step = "Done" });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tasks/DFAI-1/move")
        {
            Content = JsonContent.Create(new { step = "Done" })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TaskFlowSteps.Done, store.Find("DFAI-1")!.StepKey);
        Assert.Equal("test-user", store.GetComments("DFAI-1").Single().Author);
    }

    [Fact]
    public async Task StartAnyway_removes_queue_links_only_and_adds_a_comment()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Add("DFAI-3");
        store.Add("DFAI-4");
        store.Link("DFAI-2", "DFAI-1", TaskLinkOrigins.Queue);
        store.Link("DFAI-3", "DFAI-1", TaskLinkOrigins.Queue);
        store.Link("DFAI-4", "DFAI-1", TaskLinkOrigins.Manual);

        var result = await TaskActionEndpoints.StartAnyway(store, tasks, User, "DFAI-1", None);

        Assert.Equal(200, Status(result));
        var json = JsonSerializer.Serialize(((IValueHttpResult)result).Value);
        Assert.Contains("\"removed\":[\"DFAI-2\",\"DFAI-3\"]", json);
        Assert.Contains("\"stillBlockedBy\":[\"DFAI-4\"]", json);
        Assert.Equal(["DFAI-4"], store.Find("DFAI-1")!.Blockers.Select(blocker => blocker.Key));
        var comment = store.GetComments("DFAI-1").Single();
        Assert.Equal("Started anyway from the AI Dashboard. Removed the queue on DFAI-2, DFAI-3.", comment.Body);
        Assert.Equal(TaskCommentAuthor.System, comment.AuthorType);
        Assert.Equal(TaskFlowSteps.Selected, store.Find("DFAI-1")!.StepKey);
    }

    [Fact]
    public async Task StartAnyway_returns_409_when_the_task_is_not_queued()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Add("DFAI-3", TaskFlowSteps.Done);
        store.Link("DFAI-2", "DFAI-1", TaskLinkOrigins.Manual);
        store.Link("DFAI-3", "DFAI-1", TaskLinkOrigins.Queue);

        Assert.Equal(409, Status(await TaskActionEndpoints.StartAnyway(store, tasks, User, "DFAI-1", None)));
        Assert.Equal(2, store.Find("DFAI-1")!.Blockers.Count);
        Assert.Empty(store.GetComments("DFAI-1"));
        Assert.Equal(400, Status(await TaskActionEndpoints.StartAnyway(store, tasks, User, "bad key", None)));
    }
}
