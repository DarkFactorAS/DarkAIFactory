using AiTeam.Tasks;
using AiTeam.Tasks.Testing;

namespace AiDashboard.Tests;

public sealed class TaskQueueStoreTests
{
    [Fact]
    public void GetRunningTasks_CountsActiveStepsAndExcludesIdleDoneAndRelatives()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Selected);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.Add("DFAI-3", TaskFlowSteps.CodeReview);
        store.Add("DFAI-4", TaskFlowSteps.InReview);
        store.Add("DFAI-5", TaskFlowSteps.Backlog);
        store.Add("DFAI-6", TaskFlowSteps.ToDo);
        store.Add("DFAI-7", TaskFlowSteps.Done);
        store.Add("OTHER-1", TaskFlowSteps.InProgress);
        store.Add("DFAI-8", TaskFlowSteps.InProgress, "failed");

        Assert.Equal(
            ["DFAI-1", "DFAI-2", "DFAI-3", "DFAI-4", "DFAI-8"],
            store.GetRunningTasks("DFAI", "DFAI-99").Select(task => task.Key));
    }

    [Fact]
    public void GetRunningTasks_ExcludesSelfDescendantsAndAncestors()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-10", TaskFlowSteps.InProgress);
        store.Add("DFAI-11", TaskFlowSteps.InProgress);
        store.Add("DFAI-12", TaskFlowSteps.InProgress);
        store.Add("DFAI-13", TaskFlowSteps.InProgress);
        store.Add("DFAI-14", TaskFlowSteps.InProgress);
        store.SetSubtask("DFAI-11", "DFAI-10");
        store.SetSubtask("DFAI-12", "DFAI-11");
        store.SetSubtask("DFAI-13", "DFAI-12");

        Assert.Equal(["DFAI-14"], store.GetRunningTasks("DFAI", "DFAI-12").Select(task => task.Key));
    }

    [Fact]
    public void Link_SkipsDirectAndTransitiveCycles()
    {
        var store = new InMemoryTaskStore();
        foreach (var key in new[] { "DFAI-1", "DFAI-2", "DFAI-3" })
        {
            store.Add(key);
        }

        Assert.True(store.Link("DFAI-1", "DFAI-2"));
        Assert.True(store.Link("DFAI-2", "DFAI-3"));
        Assert.False(store.Link("DFAI-3", "DFAI-1"));
        Assert.False(store.Link("DFAI-2", "DFAI-1"));
        Assert.Empty(store.Find("DFAI-1")!.Blockers);
    }

    [Fact]
    public void Link_RoundTripsOriginKeepsExistingAndValidates()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Add("DFAI-3");

        Assert.True(store.Link("DFAI-1", "DFAI-3", TaskLinkOrigins.Queue));
        Assert.True(store.Link("DFAI-2", "DFAI-3"));
        Assert.True(store.Link("DFAI-1", "DFAI-3"));

        var blockers = store.Find("DFAI-3")!.Blockers;
        Assert.Equal(TaskLinkOrigins.Queue, blockers.Single(b => b.Key == "DFAI-1").Origin);
        Assert.Equal(TaskLinkOrigins.Manual, blockers.Single(b => b.Key == "DFAI-2").Origin);
        Assert.Throws<ArgumentException>(() => store.Link("DFAI-1", "DFAI-2", "bogus"));
        Assert.Throws<KeyNotFoundException>(() => store.Link("DFAI-1", "DFAI-404"));
    }

    [Fact]
    public void RemoveQueueLinks_RemovesOnlyQueueLinks()
    {
        var store = new InMemoryTaskStore();
        foreach (var key in new[] { "DFAI-1", "DFAI-2", "DFAI-3", "DFAI-4" })
        {
            store.Add(key);
        }

        store.Link("DFAI-3", "DFAI-4", TaskLinkOrigins.Queue);
        store.Link("DFAI-1", "DFAI-4", TaskLinkOrigins.Queue);
        store.Link("DFAI-2", "DFAI-4");

        Assert.Equal(["DFAI-1", "DFAI-3"], store.RemoveQueueLinks("DFAI-4"));
        Assert.Equal(["DFAI-2"], store.Find("DFAI-4")!.Blockers.Select(b => b.Key));
        Assert.Empty(store.RemoveQueueLinks("DFAI-4"));
    }
}
