using AiTeam.Configuration;
using AiTeam.Tasks;
using AiTeam.Tasks.Testing;

namespace AiDashboard.Tests;

public sealed class ActiveAiTaskServiceTests
{
    private static ActiveAiTaskService Service(InMemoryTaskStore store, IntegrationSettings? settings = null,
        params string[] projects) =>
        new(store, settings ?? new IntegrationSettings(), () => projects.Length == 0 ? ["DFAI"] : projects);

    [Fact]
    public async Task Returns_newest_not_done_tasks_of_the_projects_with_readable_step_names()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress, "aiagent-picked");
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.Add("OTH-1", TaskFlowSteps.InProgress);
        store.Add("DFAI-3", TaskFlowSteps.Backlog);

        var tasks = await Service(store).GetActiveAsync(CancellationToken.None);

        Assert.Equal(["DFAI-1", "DFAI-3"], tasks.Select(t => t.Key));
        Assert.Equal("In Progress", tasks[0].Status);
        Assert.Equal(TaskFlowSteps.InProgress, tasks[0].StatusKey);
        Assert.Equal(["aiagent-picked"], tasks[0].Labels);
        Assert.Equal("DFAI", tasks[0].ProjectKey);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(49, 49)]
    [InlineData(50, 50)]
    [InlineData(51, 50)]
    public async Task Counts_all_matching_tasks_while_the_list_stays_capped(int added, int listed)
    {
        var store = new InMemoryTaskStore();
        for (var i = 1; i <= added; i++)
        {
            store.Add($"DFAI-{i}");
        }
        store.Add("DFAI-100", TaskFlowSteps.Done);

        var service = Service(store);

        Assert.Equal(added, await service.CountActiveAsync(CancellationToken.None));
        Assert.Equal(listed, (await service.GetActiveAsync(CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Is_limited_to_max_tasks()
    {
        var store = new InMemoryTaskStore();
        for (var i = 1; i <= 57; i++)
        {
            store.Add($"DFAI-{i}");
        }

        var tasks = await Service(store).GetActiveAsync(CancellationToken.None);

        Assert.Equal(ActiveAiTaskService.MaxTasks, tasks.Count);
        Assert.Equal(Enumerable.Range(8, 50).Select(i => $"DFAI-{i}"), tasks.Select(t => t.Key));
    }

    [Fact]
    public async Task Tasks_are_ordered_by_key_numerically_whatever_their_update_order()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-10");
        store.Add("DFAI-2");
        store.Add("DFAI-9");

        var tasks = await Service(store).GetActiveAsync(CancellationToken.None);

        Assert.Equal(["DFAI-2", "DFAI-9", "DFAI-10"], tasks.Select(t => t.Key));
    }

    [Fact]
    public async Task Ordering_by_key_applies_to_the_most_recently_updated_tasks_only()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-20");
        store.Add("DFAI-3");
        store.Add("DFAI-11");
        store.Add("DFAI-4");
        store.Add("DFAI-10");
        store.Add("DFAI-2");
        for (var i = 100; i < 145; i++)
        {
            store.Add($"DFAI-{i}");
        }

        var tasks = await Service(store).GetActiveAsync(CancellationToken.None);

        Assert.Equal(50, tasks.Count);
        Assert.Equal("DFAI-2", tasks[0].Key);
        Assert.DoesNotContain(tasks, t => t.Key is "DFAI-1" or "DFAI-20");
    }

    [Fact]
    public async Task Active_statuses_match_step_keys_or_names_and_unknown_ones_show_nothing()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.InProgress);
        store.Add("DFAI-2", TaskFlowSteps.InReview);
        store.Add("DFAI-3", TaskFlowSteps.Selected);
        var settings = new IntegrationSettings();
        settings.Dashboard.ActiveStatuses = ["in progress", "InReview"];

        Assert.Equal(["DFAI-1", "DFAI-2"],
            (await Service(store, settings).GetActiveAsync(CancellationToken.None)).Select(t => t.Key));

        settings.Dashboard.ActiveStatuses = ["No such status"];
        Assert.Empty(await Service(store, settings).GetActiveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Excluded_projects_are_left_out_and_the_list_is_still_filled_up_to_max()
    {
        var store = new InMemoryTaskStore();
        for (var i = 1; i <= 50; i++)
        {
            store.Add($"DFAI-{i}");
        }

        for (var i = 1; i <= 60; i++)
        {
            store.Add($"OTH-{i}");
        }

        var service = Service(store, null, "DFAI", "OTH");

        var tasks = await service.GetActiveAsync(CancellationToken.None, ["oth"]);
        Assert.Equal(50, tasks.Count);
        Assert.All(tasks, t => Assert.Equal("DFAI", t.ProjectKey));
        Assert.Empty(await service.GetActiveAsync(CancellationToken.None, ["DFAI", "OTH"]));
        Assert.Equal(50, (await service.GetActiveAsync(CancellationToken.None)).Count(t => t.ProjectKey == "OTH"));
    }

    [Fact]
    public async Task Without_projects_nothing_is_returned()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");

        Assert.Empty(await new ActiveAiTaskService(store, new IntegrationSettings(), () => [])
            .GetActiveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Find_returns_tasks_in_any_step_but_only_of_configured_projects()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1", TaskFlowSteps.Done);
        store.Add("OTH-1");
        var service = Service(store);

        Assert.Equal("Done", (await service.FindAsync("DFAI-1", CancellationToken.None))!.StatusKey);
        Assert.Null(await service.FindAsync("OTH-1", CancellationToken.None));
        Assert.Null(await service.FindAsync("DFAI-9", CancellationToken.None));
        Assert.Null(await service.FindAsync("not a key", CancellationToken.None));
    }

    [Fact]
    public async Task Parent_without_subtasks_has_zero_counts()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");

        var task = Assert.Single(await Service(store).GetActiveAsync(CancellationToken.None));

        Assert.Equal(0, task.SubtaskTotal);
        Assert.Equal(0, task.SubtaskDone);
        Assert.Empty(task.Subtasks);
    }

    [Fact]
    public async Task Parent_counts_partially_done_subtasks_including_those_not_shown_as_cards()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.Add("DFAI-3", TaskFlowSteps.InProgress);
        store.Add("DFAI-4", TaskFlowSteps.Backlog);
        store.SetSubtask("DFAI-2", "DFAI-1");
        store.SetSubtask("DFAI-3", "DFAI-1");
        store.SetSubtask("DFAI-4", "DFAI-1");

        var tasks = await Service(store).GetActiveAsync(CancellationToken.None);
        var parent = tasks.Single(t => t.Key == "DFAI-1");

        Assert.Equal(3, parent.SubtaskTotal);
        Assert.Equal(1, parent.SubtaskDone);
        Assert.Equal(["DFAI-2", "DFAI-3", "DFAI-4"], parent.Subtasks.Select(s => s.Key));
        Assert.True(parent.Subtasks[0].Done);
        Assert.False(parent.Subtasks[1].Done);
    }

    [Fact]
    public async Task WaitingSince_of_a_plain_task_is_its_own_utc_iso_value()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.SetWaitingSince("DFAI-1", new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc));

        var task = await Service(store).FindAsync("DFAI-1", CancellationToken.None);

        Assert.Equal("2026-03-01T10:00:00.000Z", task!.WaitingSince);
    }

    [Fact]
    public async Task WaitingSince_is_null_without_a_value()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");

        var task = await Service(store).FindAsync("DFAI-1", CancellationToken.None);

        Assert.Null(task!.WaitingSince);
    }

    [Fact]
    public async Task Subtask_returns_its_own_WaitingSince_and_the_mastertask_the_oldest_of_its_waiting_subtasks()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Add("DFAI-3");
        store.Add("DFAI-4");
        store.SetSubtask("DFAI-2", "DFAI-1");
        store.SetSubtask("DFAI-3", "DFAI-1");
        store.SetSubtask("DFAI-4", "DFAI-1");
        store.SetWaitingSince("DFAI-1", new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc));
        store.SetWaitingSince("DFAI-2", new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc));
        store.SetWaitingSince("DFAI-3", new DateTime(2026, 3, 2, 8, 30, 0, DateTimeKind.Utc));

        var parent = await Service(store).FindAsync("DFAI-1", CancellationToken.None);

        Assert.Equal("2026-03-02T08:30:00.000Z", parent!.WaitingSince);
        Assert.Equal(["2026-03-03T09:00:00.000Z", "2026-03-02T08:30:00.000Z", null],
            parent.Subtasks.Select(s => s.WaitingSince));
    }

    [Fact]
    public async Task Mastertask_without_waiting_subtasks_falls_back_to_its_own_value()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.SetSubtask("DFAI-2", "DFAI-1");
        var service = Service(store);

        Assert.Null((await service.FindAsync("DFAI-1", CancellationToken.None))!.WaitingSince);

        store.SetWaitingSince("DFAI-1", new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("2026-03-05T00:00:00.000Z", (await service.FindAsync("DFAI-1", CancellationToken.None))!.WaitingSince);
    }

    [Fact]
    public async Task Subtask_exposes_its_flags()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.InReview);
        store.SetSubtask("DFAI-2", "DFAI-1");
        store.AddFlag("DFAI-2", "aiagent-merge-requested");

        var task = await Service(store).FindAsync("DFAI-1", CancellationToken.None);

        Assert.Contains("aiagent-merge-requested", task!.Subtasks.Single().Flags!);
    }

    [Fact]
    public async Task Parent_with_all_subtasks_done_counts_them_all()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.SetSubtask("DFAI-2", "DFAI-1");

        var task = await Service(store).FindAsync("DFAI-1", CancellationToken.None);

        Assert.Equal(1, task!.SubtaskTotal);
        Assert.Equal(1, task.SubtaskDone);
    }

    [Fact]
    public async Task Count_and_subtasks_respect_excluded_projects_with_a_capped_list()
    {
        var store = new InMemoryTaskStore();
        for (var i = 3; i <= 52; i++)
        {
            store.Add($"DFAI-{i}");
        }
        store.Add("DFAI-1");
        store.Add("DFAI-2", TaskFlowSteps.Done);
        store.SetSubtask("DFAI-2", "DFAI-1");
        store.Add("OTH-1", TaskFlowSteps.Done);
        store.SetSubtask("OTH-1", "DFAI-1");

        var service = Service(store, null, "DFAI", "OTH");
        var tasks = await service.GetActiveAsync(CancellationToken.None, ["oth"]);

        Assert.Equal(51, await service.CountActiveAsync(CancellationToken.None, ["oth"]));
        Assert.Equal(50, tasks.Count);
        var parent = tasks.Single(task => task.Key == "DFAI-1");
        Assert.Equal(1, parent.SubtaskTotal);
        Assert.Equal(1, parent.SubtaskDone);
        Assert.Equal(["DFAI-2"], parent.Subtasks.Select(task => task.Key));
        var unfilteredParent = (await service.GetActiveAsync(CancellationToken.None)).Single(task => task.Key == "DFAI-1");
        Assert.Equal(2, unfilteredParent.SubtaskTotal);
    }

    [Fact]
    public async Task QueuedBehind_lists_only_open_queue_blockers()
    {
        var store = new InMemoryTaskStore();
        store.Add("DFAI-1");
        store.Add("DFAI-2");
        store.Add("DFAI-3");
        store.Add("DFAI-4", TaskFlowSteps.Done);
        store.Link("DFAI-2", "DFAI-1", TaskLinkOrigins.Queue);
        store.Link("DFAI-3", "DFAI-1", TaskLinkOrigins.Manual);
        store.Link("DFAI-4", "DFAI-1", TaskLinkOrigins.Queue);
        var service = new ActiveAiTaskService(store, new IntegrationSettings(), () => ["DFAI"]);

        var task = await service.FindAsync("DFAI-1", CancellationToken.None);

        Assert.Equal(["DFAI-2"], task!.QueuedBehind);
    }
}
