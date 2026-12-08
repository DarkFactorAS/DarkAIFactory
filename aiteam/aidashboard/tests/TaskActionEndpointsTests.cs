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

    [Fact]
    public async Task Comments_are_added_with_the_user_as_author_and_the_latest_are_listed()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1");

        Assert.Equal(201, Status(await TaskActionEndpoints.AddComment(store, tasks, User, "DFAI-1", new(" hi "), None)));
        Assert.Equal(400, Status(await TaskActionEndpoints.AddComment(store, tasks, User, "DFAI-1", new(" "), None)));
        Assert.Equal(404, Status(await TaskActionEndpoints.AddComment(store, tasks, User, "OTH-1", new("x"), None)));

        var comment = Assert.Single(store.GetComments("DFAI-1"));
        Assert.Equal(("alice", "hi"), (comment.Author, comment.Body));
        Assert.Equal(200, Status(await TaskActionEndpoints.GetComments(store, tasks, "DFAI-1", None)));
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
    }

    [Fact]
    public async Task Merge_needs_ready_to_merge_without_failure()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.InReview, Labels.ReadyToMergeLabel);
        store.Add("DFAI-2", TaskFlowSteps.InReview, Labels.ReadyToMergeLabel, Labels.FailureLabel);

        Assert.Equal(200, Status(await TaskActionEndpoints.Merge(store, tasks, new FixedLabels(), "DFAI-1", None)));
        Assert.Contains(Labels.MergeRequestedLabel, store.Find("DFAI-1")!.Flags);
        Assert.Equal(409, Status(await TaskActionEndpoints.Merge(store, tasks, new FixedLabels(), "DFAI-2", None)));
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
    public async Task Start_moves_a_backlog_task_to_selected()
    {
        var (store, tasks) = Setup();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);

        Assert.Equal(200, Status(await TaskActionEndpoints.Start(store, tasks, "DFAI-1", None)));
        Assert.Equal(TaskFlowSteps.Selected, store.Find("DFAI-1")!.StepKey);
        Assert.Equal(409, Status(await TaskActionEndpoints.Start(store, tasks, "DFAI-2", None)));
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
}
