using AiDashboard.Agents;
using AiTeam.Configuration;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;

namespace AiDashboard.Tests;

public sealed class ActiveAiTaskServiceStuckTests
{
    private const int Threshold = 10;

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero);
    }

    private static AgentView Agent(string? issueKey, string? capability = "builder", string state = "Running",
        bool enabled = true, DateTime? heartbeat = null) =>
        new(1, "a", "r", "b", "p", null, enabled, DateTime.UtcNow, DateTime.UtcNow, [], [],
            new AgentStatusView(state, issueKey, capability, heartbeat ?? DateTime.UtcNow));

    // The store stamps StepEnteredAt itself; the clock is set relative to the oldest task so the boundary is exact.
    private static async Task<IReadOnlyList<ActiveAiTask>> Run(
        InMemoryTaskStore store, TimeSpan sinceEntered, params AgentView[] agents)
    {
        var entered = store.Find("DFAI-1")!.StepEnteredAt!.Value;
        var now = entered + sinceEntered;
        var agentList = agents.Select(a => a with { Status = a.Status! with { HeartbeatAt = now } }).ToList();
        var settings = new IntegrationSettings();
        settings.Dashboard.StuckTaskMinutes = Threshold;
        var service = new ActiveAiTaskService(store, settings, () => ["DFAI"], () => agentList, new FixedClock(now));
        return await service.GetActiveAsync(CancellationToken.None);
    }

    private static readonly TimeSpan Over = TimeSpan.FromMinutes(Threshold) + TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Task_in_progress_longer_than_threshold_is_stuck()
    {
        var store = new InMemoryTaskStore();
        var entered = store.Add("DFAI-1", TaskFlowSteps.InProgress).StepEnteredAt!.Value;

        var task = Assert.Single(await Run(store, Over));

        Assert.True(task.Stuck);
        Assert.Equal(ActiveAiTaskService.FormatWaitingSince(entered), task.StuckSince);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public async Task Threshold_is_exclusive(int secondsOverThreshold, bool expectedStuck)
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        var elapsed = TimeSpan.FromMinutes(Threshold) + TimeSpan.FromSeconds(secondsOverThreshold);

        var task = Assert.Single(await Run(store, elapsed));

        Assert.Equal(expectedStuck, task.Stuck);
    }

    [Fact]
    public async Task Backlog_and_done_steps_are_never_stuck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Backlog);
        store.Add("DFAI-2", TaskFlowSteps.Done);

        var tasks = await Run(store, Over);

        Assert.All(tasks, task => Assert.False(task.Stuck));
        Assert.All(tasks, task => Assert.Null(task.StuckSince));
    }

    [Fact]
    public async Task Task_waiting_for_a_human_is_not_stuck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        store.SetWaitingSince("DFAI-1", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.False(Assert.Single(await Run(store, Over)).Stuck);
    }

    [Fact]
    public async Task Task_claimed_by_a_working_agent_is_not_stuck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);

        Assert.False(Assert.Single(await Run(store, Over, Agent("dfai-1"))).Stuck);
        Assert.True(Assert.Single(await Run(store, Over, Agent("DFAI-1", state: "Idle"))).Stuck);
        Assert.True(Assert.Single(await Run(store, Over, Agent("DFAI-1", capability: "jira"))).Stuck);
        Assert.True(Assert.Single(await Run(store, Over, Agent("DFAI-1", enabled: false))).Stuck);
        Assert.True(Assert.Single(await Run(store, Over, Agent("DFAI-9"))).Stuck);
    }

    [Fact]
    public async Task Subtask_whose_mastertask_is_claimed_is_not_stuck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        store.Add("DFAI-2", TaskFlowSteps.InProgress);
        store.SetSubtask("DFAI-2", "DFAI-1");

        var master = Assert.Single(await Run(store, Over, Agent("DFAI-1")), t => t.Key == "DFAI-1");

        Assert.False(master.Stuck);
        Assert.False(Assert.Single(master.Subtasks).Stuck);
    }

    [Fact]
    public async Task Mastertask_is_stuck_when_a_subtask_is_stuck_with_the_oldest_since()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        var first = store.Add("DFAI-2", TaskFlowSteps.InProgress).StepEnteredAt!.Value;
        store.Add("DFAI-3", TaskFlowSteps.InProgress);
        store.Add("DFAI-4", TaskFlowSteps.InProgress);
        foreach (var key in new[] { "DFAI-2", "DFAI-3", "DFAI-4" })
        {
            store.SetSubtask(key, "DFAI-1");
        }

        store.SetWaitingSince("DFAI-2", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        // The store ticks one second per task, so add slack to keep the later subtasks beyond the threshold.
        var master = Assert.Single(await Run(store, Over + TimeSpan.FromSeconds(10)), t => t.Key == "DFAI-1");

        Assert.True(master.Stuck);
        Assert.Equal([false, true, true], master.Subtasks.Select(s => s.Stuck));
        Assert.Equal(master.Subtasks[1].StuckSince, master.StuckSince);
        Assert.NotEqual(ActiveAiTaskService.FormatWaitingSince(first), master.StuckSince);
    }

    [Fact]
    public async Task Mastertask_is_not_stuck_when_no_subtask_is_stuck()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.SetSubtask("DFAI-2", "DFAI-1");

        var master = Assert.Single(await Run(store, Over), t => t.Key == "DFAI-1");

        Assert.False(master.Stuck);
        Assert.Null(master.StuckSince);
    }

    [Fact]
    public void Falls_back_to_updated_without_step_entered_at()
    {
        var steps = new InMemoryTaskStore().GetSteps();
        var updated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var task = new WorkTask(1, "DFAI-1", "DFAI", "t", "d", TaskFlowSteps.InProgress, TaskIssueTypes.Task, null, 0,
            null, null, null, updated, updated);
        var context = new StuckContext(new HashSet<string>(), updated + Over, TimeSpan.FromMinutes(Threshold), steps);

        Assert.Equal(updated, context.OwnSince(task));
    }
}
