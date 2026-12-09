using AiDashboard.Tasks;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class TaskFlowEndpointsTests
{
    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;

    [Fact]
    public void New_step_is_added_after_the_last_and_can_be_deleted_when_empty()
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(200, Status(TaskFlowEndpoints.SaveStep(store, "QA", new("Quality check", null, null, "InProgress", null, "QA", null, null))));
        var step = store.GetSteps().Last();
        Assert.Equal(("QA", "Quality check", TaskStepCategory.InProgress, false), (step.Key, step.Name, step.Category, step.IsSystem));

        store.Add("DFAI-1", "QA");
        Assert.Equal(409, Status(TaskFlowEndpoints.DeleteStep(store, "QA")));
        store.MoveTo("DFAI-1", TaskFlowSteps.Done);
        Assert.Equal(204, Status(TaskFlowEndpoints.DeleteStep(store, "QA")));
        Assert.Equal(404, Status(TaskFlowEndpoints.DeleteStep(store, "QA")));
    }

    [Fact]
    public void System_steps_can_be_renamed_but_not_recategorized_or_deleted()
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(200, Status(TaskFlowEndpoints.SaveStep(store, TaskFlowSteps.InReview, new("Peer review", null, null, null, null, "Peer Review", null, null))));
        Assert.Equal("Peer review", store.GetSteps().Single(s => s.Key == TaskFlowSteps.InReview).Name);
        Assert.Equal(400, Status(TaskFlowEndpoints.SaveStep(store, TaskFlowSteps.InReview, new("x", null, null, "Done", null, null, null, null))));
        Assert.Equal(409, Status(TaskFlowEndpoints.DeleteStep(store, TaskFlowSteps.InReview)));
        Assert.Equal(400, Status(TaskFlowEndpoints.SaveStep(store, TaskFlowSteps.Selected, new("Selected", null, null, null, false, null, null, null))));
    }

    [Theory]
    [InlineData("bad key", "Name", null, null, null)]
    [InlineData("QA", "", null, null, null)]
    [InlineData("QA", "Name", "Later", null, null)]
    [InlineData("QA", "Name", "99", null, null)]
    [InlineData("QA", "Name", null, "Done", null)]
    [InlineData("QA", "Name", null, "Done", "Sometimes")]
    [InlineData("QA", "Name", null, "Done", "99")]
    [InlineData("QA", "Name", null, "Nowhere", "BlockersDone")]
    [InlineData("QA", "Name", null, "QA", "BlockersDone")]
    public void Invalid_steps_are_rejected(string key, string name, string? category, string? target, string? when)
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(400, Status(TaskFlowEndpoints.SaveStep(store, key, new(name, null, null, category, null, null, target, when))));
    }

    [Fact]
    public void Automatic_move_is_stored()
    {
        var store = new InMemoryTaskStore();

        Assert.Equal(200, Status(TaskFlowEndpoints.SaveStep(store, "Waiting", new("Waiting", null, null, null, null, null, "Selected", "blockersdone"))));
        var step = store.GetSteps().Single(s => s.Key == "Waiting");
        Assert.Equal((TaskFlowSteps.Selected, TaskAutoAdvance.BlockersDone), (step.AutoAdvanceTo, step.AutoAdvanceWhen));
    }

    [Fact]
    public void Flags_are_saved_and_deleted_only_when_unused_and_not_system()
    {
        var store = new InMemoryTaskStore();
        store.Flags.Add(new TaskFlag("aiagent-failed", "Failed", string.Empty, true));

        Assert.Equal(200, Status(TaskFlowEndpoints.SaveFlag(store, "needs-design", new("Needs design", null))));
        Assert.Equal("Needs design", store.GetFlags().Single(f => f.Key == "needs-design").Name);
        Assert.Equal(400, Status(TaskFlowEndpoints.SaveFlag(store, "bad flag", new("x", null))));
        Assert.Equal(400, Status(TaskFlowEndpoints.SaveFlag(store, "ok", new(" ", null))));

        store.Add("DFAI-1", TaskFlowSteps.Selected, "needs-design");
        Assert.Equal(409, Status(TaskFlowEndpoints.DeleteFlag(store, "needs-design")));
        store.RemoveFlag("DFAI-1", "needs-design");
        Assert.Equal(204, Status(TaskFlowEndpoints.DeleteFlag(store, "needs-design")));
        Assert.Equal(409, Status(TaskFlowEndpoints.DeleteFlag(store, "aiagent-failed")));
    }
}
