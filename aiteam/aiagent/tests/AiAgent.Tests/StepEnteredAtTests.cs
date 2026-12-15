using AiTeam.Tasks;
using AiTeam.Tasks.Testing;

namespace AiAgent.Tests;

public sealed class StepEnteredAtTests
{
    [Fact]
    public void CreateSetsStepEnteredAt()
    {
        var store = new InMemoryTaskStore();
        Assert.NotNull(store.Create(new NewWorkTask("DFAI", "t", "d")).StepEnteredAt);
        Assert.NotNull(store.Add("DFAI-50").StepEnteredAt);
    }

    [Fact]
    public void MoveToDifferentStepUpdatesStepEnteredAt()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1", TaskFlowSteps.Selected);
        store.MoveTo("DFAI-1", TaskFlowSteps.InProgress);
        Assert.True(store.Find("DFAI-1")!.StepEnteredAt > task.StepEnteredAt);
    }

    [Fact]
    public void MoveToSameStepKeepsStepEnteredAt()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1", TaskFlowSteps.Selected);
        store.MoveTo("DFAI-1", TaskFlowSteps.Selected);
        Assert.Equal(task.StepEnteredAt, store.Find("DFAI-1")!.StepEnteredAt);
    }

    [Fact]
    public void CommentFlagAndTextEditsKeepStepEnteredAt()
    {
        var store = new InMemoryTaskStore();
        var task = store.Add("DFAI-1");
        store.AddComment("DFAI-1", "a", "hi");
        store.AddFlag("DFAI-1", "x");
        store.RemoveFlag("DFAI-1", "x");
        store.Update("DFAI-1", "new", "desc");
        var after = store.Find("DFAI-1")!;
        Assert.Equal(task.StepEnteredAt, after.StepEnteredAt);
        Assert.True(after.Updated > task.Updated);
    }

    [Fact]
    public void StoreSqlSetsStepEnteredAtOnlyOnStepChange()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../../shared/TaskStore.cs"));
        Assert.Equal(2, source.Split("LEFT JOIN `task_flow_steps` source_step ON source_step.`step_key` = t.`flow_step`").Length - 1);
        Assert.Equal(2, source.Split("CASE WHEN t.`step_entered_at` IS NULL OR source_step.`step_key` IS NULL OR source_step.`step_key` <> @step").Length - 1);
        Assert.Equal(2, source.Split("THEN CURRENT_TIMESTAMP ELSE t.`step_entered_at` END").Length - 1);
        Assert.Contains("`completed_at`, `step_entered_at`)", source);
    }
}
