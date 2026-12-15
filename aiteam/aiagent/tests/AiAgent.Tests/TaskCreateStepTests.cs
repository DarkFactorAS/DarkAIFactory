using AiTeam.Tasks;
using AiTeam.Tasks.Testing;

namespace AiAgent.Tests;

public sealed class TaskCreateStepTests
{
    [Theory]
    [InlineData("ToDo")]
    [InlineData("todo")]
    [InlineData(" ToDo ")]
    [InlineData("To Do")]
    public void Create_RedirectsToDoToBacklog(string step)
    {
        var store = new InMemoryTaskStore();
        var task = store.Create(new NewWorkTask("DFAI", "t", "d", step));
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
    }

    [Fact]
    public void CreateLinkedToJira_RedirectsToDoToBacklog()
    {
        var store = new InMemoryTaskStore();
        var task = store.CreateLinkedToJira(new NewWorkTask("DFAI", "t", "d", TaskFlowSteps.ToDo), "DFAI-1");
        Assert.Equal(TaskFlowSteps.Backlog, task.StepKey);
    }

    [Fact]
    public void Create_KeepsOtherSteps()
    {
        var store = new InMemoryTaskStore();
        var task = store.Create(new NewWorkTask("DFAI", "t", "d", TaskFlowSteps.Selected));
        Assert.Equal(TaskFlowSteps.Selected, task.StepKey);
    }

    [Fact]
    public void BacklogTask_CanStillMoveToToDo()
    {
        var store = new InMemoryTaskStore();
        var task = store.Create(new NewWorkTask("DFAI", "t", "d", TaskFlowSteps.ToDo));
        store.MoveTo(task.Key, TaskFlowSteps.ToDo);
        Assert.Equal(TaskFlowSteps.ToDo, store.Find(task.Key)!.StepKey);
    }
}
