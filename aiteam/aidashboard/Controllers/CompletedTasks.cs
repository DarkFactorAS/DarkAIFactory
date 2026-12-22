using System.Globalization;
using AiDashboard.Tasks;
using AiDashboard.Agents;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Stats;

/// <summary>One completed (Done) task that AI agents worked on, with its aggregated usage.</summary>
public sealed record CompletedTask(
    string Key, string Summary, DateTimeOffset CompletedAt, decimal? CostUsd,
    long? AiDurationMs, double? WallClockMs, IReadOnlyList<string> Agents, bool WontFix = false,
    string? JiraKey = null);

public sealed record DoneIssue(
    string Key, string Summary, DateTimeOffset CompletedAt, bool WontFix = false, string? JiraKey = null);

public interface IDoneTaskSource
{
    // Done tasks of the given projects, newest first by completion time.
    Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int? maxResults, CancellationToken cancellationToken,
        TimeSpan? window = null);
}

/// <summary>A subtask (any completion state) of a master task completed on the requested day.</summary>
public sealed record DaySubtask(string Key, string Title);

/// <summary>A master task completed on the requested day, with all of its subtasks; CompletedAt holds its UTC completion time.</summary>
public sealed record DayMasterTask(
    string Key, string Title, string Description, IReadOnlyList<DaySubtask> Subtasks,
    DateTimeOffset? CompletedAt = null);

public interface ICompletedDaySource
{
    // Master tasks (no parent) of the projects whose own completion falls on the day (UTC unless an offset is given), with all their subtasks.
    Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedOnAsync(
        IReadOnlyCollection<string> projectKeys, DateOnly day, CancellationToken cancellationToken);

    // Same, but the day is the calendar day at the given UTC offset (the chart's local day).
    Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedOnAsync(
        IReadOnlyCollection<string> projectKeys, DateOnly day, TimeSpan utcOffset, CancellationToken cancellationToken) =>
        GetMastersCompletedOnAsync(projectKeys, day, cancellationToken);
}

public sealed record CompletedDaySubtaskDto(string Key, string Title, decimal? CostUsd, long? AiDurationMs);

public sealed record CompletedDayMasterDto(
    string Key, string Title, string Description, decimal? CostUsd, long? AiDurationMs,
    IReadOnlyList<CompletedDaySubtaskDto> Subtasks, DateTimeOffset? CompletedAt = null);

/// <summary>Done tasks from the task store, ordered and filtered by when they entered a Done step.</summary>
public sealed class TaskDoneSource(ITaskStore store, TimeProvider? clock = null) : IDoneTaskSource, ICompletedDaySource
{
    public Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedOnAsync(
        IReadOnlyCollection<string> projectKeys, DateOnly day, CancellationToken cancellationToken) =>
        GetMastersCompletedOnAsync(projectKeys, day, TimeSpan.Zero, cancellationToken);

    public Task<IReadOnlyList<DayMasterTask>> GetMastersCompletedOnAsync(
        IReadOnlyCollection<string> projectKeys, DateOnly day, TimeSpan utcOffset, CancellationToken cancellationToken)
    {
        if (projectKeys.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<DayMasterTask>>([]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dayStart = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), utcOffset);
        var masters = SearchDoneSince(projectKeys, dayStart, cancellationToken)
            .Where(task => task.CompletedAt is not null && !task.IsSubTask && task.ParentKey is null
                && DateOnly.FromDateTime(ToUtc(task.CompletedAt.Value).ToOffset(utcOffset).DateTime) == day)
            .ToList();
        if (masters.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<DayMasterTask>>([]);
        }

        var wanted = masters.Select(master => master.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var subtasks = store.Search(new TaskQuery(projectKeys))
            .Where(task => task.IsSubTask && task.ParentKey is { } parent && wanted.Contains(parent))
            .ToLookup(task => task.ParentKey!, StringComparer.OrdinalIgnoreCase);
        return Task.FromResult<IReadOnlyList<DayMasterTask>>(masters
            .Select(master => new DayMasterTask(
                master.Key, master.Title, master.Description,
                subtasks[master.Key].OrderBy(sub => sub.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(sub => new DaySubtask(sub.Key, sub.Title)).ToList(),
                ToUtc(master.CompletedAt!.Value)))
            .ToList());
    }

    public Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int? maxResults, CancellationToken cancellationToken,
        TimeSpan? window = null)
    {
        if (projectKeys.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<DoneIssue>>([]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var since = window is { } span ? (clock ?? TimeProvider.System).GetUtcNow() - span : DateTimeOffset.MinValue;
        IReadOnlyList<WorkTask> tasks;
        if (maxResults is null && window is not null)
        {
            tasks = SearchDoneSince(projectKeys, since, cancellationToken);
        }
        else
        {
            tasks = SearchDone(projectKeys, maxResults);
        }

        return Task.FromResult<IReadOnlyList<DoneIssue>>(tasks
            .Where(task => task.CompletedAt is not null)
            .Select(task => new DoneIssue(
                task.Key, task.Title,
                ToUtc(task.CompletedAt!.Value),
                task.Flags.Contains(TaskActionEndpoints.WontFixLabel, StringComparer.OrdinalIgnoreCase), task.JiraKey))
            .Where(issue => issue.CompletedAt >= since)
            .ToList());
    }

    private const int InitialWindowBatch = 200;

    private static DateTimeOffset ToUtc(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    // The store has no completion-time predicate: read newest-first in growing
    // limits and stop once a row older than `since` appears, so only the
    // requested period (plus at most one doubling) is ever loaded.
    private IReadOnlyList<WorkTask> SearchDoneSince(
        IReadOnlyCollection<string> projectKeys, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var limit = InitialWindowBatch;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tasks = SearchDone(projectKeys, limit);
            var reachedOlder = tasks.Any(task => task.CompletedAt is null
                || ToUtc(task.CompletedAt.Value) < since);
            if (tasks.Count < limit || reachedOlder)
            {
                return tasks;
            }

            limit *= 2;
        }
    }

    private IReadOnlyList<WorkTask> SearchDone(IReadOnlyCollection<string> projectKeys, int? limit) =>
        store.Search(new TaskQuery(projectKeys)
        {
            Categories = [TaskStepCategory.Done],
            Order = TaskOrder.CompletedDescending,
            Limit = limit
        });
}

public static class CompletedTasksEndpoint
{
    public const int RecentDays = 7;
    private const int TotalsBatchSize = 500;
    public static readonly TimeSpan Last24Hours = TimeSpan.FromHours(24);
    public static readonly TimeSpan Last7Days = TimeSpan.FromDays(RecentDays);

    // Deliberately longer than 7 weeks / 7 months so the client always gets complete calendar
    // weeks (Monday start) and months, even with timezone offsets up to +-14 h.
    public static readonly TimeSpan Last7Weeks = TimeSpan.FromDays(56);
    public static readonly TimeSpan Last7Months = TimeSpan.FromDays(220);

    public static async Task<IResult> HandleAsync(
        IDoneTaskSource jira,
        IAgentDefinitionRepository agents,
        ICompletedTaskRepository tasks,
        CancellationToken cancellationToken,
        string? range = null,
        string? projects = null)
    {
        TimeSpan window;
        switch (range)
        {
            case null:
            case "last24Hours":
                window = Last24Hours;
                break;
            case "last7Days":
                window = Last7Days;
                break;
            case "last7Weeks":
                window = Last7Weeks;
                break;
            case "last7Months":
                window = Last7Months;
                break;
            default:
                return Results.BadRequest(new
                {
                    error = "range must be 'last24Hours', 'last7Days', 'last7Weeks' or 'last7Months'."
                });
        }

        IReadOnlyList<string> projectKeys;
        try
        {
            projectKeys = agents.ListBuilderProjectKeys();
            if (projects is not null)
            {
                var requested = projects.Split(',', StringSplitOptions.TrimEntries);
                var configured = agents.ListProjectKeys().ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (requested.Any(key => !configured.Contains(key)))
                {
                    return Results.BadRequest(new { error = "projects must contain only configured project keys." });
                }

                var selected = requested.ToHashSet(StringComparer.OrdinalIgnoreCase);
                projectKeys = projectKeys.Where(selected.Contains).ToList();
            }
        }
        catch (Exception ex)
        {
            return DatabaseFailure(ex);
        }

        IReadOnlyList<DoneIssue> candidates;
        try
        {
            candidates = await jira.GetRecentDoneIssuesAsync(projectKeys, null, cancellationToken,
                window);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            // Log only the exception type; messages and URLs could carry credential material.
            DashboardLog.LogOutput(DFLogLevel.ERROR, "CompletedTasks",
                $"Failed to load completed tasks ({ex.GetType().Name}).");
            return Results.Json(
                new { error = "Unable to load completed tasks." },
                statusCode: StatusCodes.Status502BadGateway);
        }

        if (candidates.Count == 0)
        {
            return Results.Ok(new List<CompletedTask>());
        }

        var since = DateTimeOffset.UtcNow - window;
        candidates = candidates.Where(candidate => candidate.CompletedAt >= since).ToList();
        if (candidates.Count == 0)
        {
            return Results.Ok(new List<CompletedTask>());
        }

        var totals = new List<IssueRunTotals>();
        try
        {
            // Batch the lookups so a busy project never produces one oversized IN (...) query.
            foreach (var batch in candidates.Select(candidate => candidate.Key).Chunk(TotalsBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                totals.AddRange(tasks.ListIssueTotals(batch.ToList()));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            return DatabaseFailure(ex);
        }

        // MySQL collation is case-insensitive, so match keys the same way.
        var byKey = totals.ToDictionary(total => total.IssueKey, StringComparer.OrdinalIgnoreCase);
        var result = candidates
            .Where(candidate => byKey.ContainsKey(candidate.Key))
            .Select(candidate =>
            {
                var total = byKey[candidate.Key];
                return new CompletedTask(
                    candidate.Key, candidate.Summary, candidate.CompletedAt,
                    total.CostUsd, total.LlmDurationMs, total.WallClockMs, total.AgentNames,
                    candidate.WontFix, candidate.JiraKey);
            })
            .ToList();
        return Results.Ok(result);
    }

    public static async Task<IResult> HandleDetailAsync(
        ICompletedDaySource source,
        IAgentDefinitionRepository agents,
        ICompletedTaskRepository tasks,
        CancellationToken cancellationToken,
        string? day = null,
        int? utcOffsetMinutes = null,
        string? projects = null)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return Results.BadRequest(new { error = "day must be a date in the format yyyy-MM-dd." });
        }

        // Minutes east of UTC, so the day matches the client's local calendar day.
        if (utcOffsetMinutes is not (null or (>= -840 and <= 840)))
        {
            return Results.BadRequest(new { error = "utcOffsetMinutes must be between -840 and 840." });
        }

        var offset = TimeSpan.FromMinutes(utcOffsetMinutes ?? 0);
        try
        {
            IReadOnlyList<string> projectKeys = agents.ListBuilderProjectKeys();
            if (projects is not null)
            {
                var requested = projects.Split(',', StringSplitOptions.TrimEntries);
                var configured = agents.ListProjectKeys().ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (requested.Any(key => !configured.Contains(key)))
                {
                    return Results.BadRequest(new { error = "projects must contain only configured project keys." });
                }

                var selected = requested.ToHashSet(StringComparer.OrdinalIgnoreCase);
                projectKeys = projectKeys.Where(selected.Contains).ToList();
            }

            var masters = await source.GetMastersCompletedOnAsync(
                projectKeys, date, offset, cancellationToken);
            var keys = masters.SelectMany(m => m.Subtasks.Select(s => s.Key).Prepend(m.Key)).ToList();
            var totals = new List<IssueRunTotals>();
            foreach (var batch in keys.Chunk(TotalsBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                totals.AddRange(tasks.ListIssueTotals(batch.ToList()));
            }

            var byKey = totals.GroupBy(total => total.IssueKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var result = masters
                .OrderBy(master => master.CompletedAt is null)
                .ThenByDescending(master => master.CompletedAt)
                .ThenBy(master => master.Key, StringComparer.OrdinalIgnoreCase)
                .Select(master =>
                {
                    var subs = master.Subtasks
                        .Select(sub => new CompletedDaySubtaskDto(
                            sub.Key, sub.Title,
                            byKey.GetValueOrDefault(sub.Key)?.CostUsd, byKey.GetValueOrDefault(sub.Key)?.LlmDurationMs))
                        .ToList();
                    var own = byKey.GetValueOrDefault(master.Key);
                    return new CompletedDayMasterDto(
                        master.Key, master.Title, master.Description,
                        Sum(subs.Select(s => s.CostUsd).Prepend(own?.CostUsd)),
                        Sum(subs.Select(s => s.AiDurationMs).Prepend(own?.LlmDurationMs)),
                        subs, master.CompletedAt);
                })
                .ToList();
            return Results.Ok(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            return DatabaseFailure(ex);
        }
    }

    private static decimal? Sum(IEnumerable<decimal?> values) =>
        values.Any(v => v is not null) ? values.Sum(v => v ?? 0m) : null;

    private static long? Sum(IEnumerable<long?> values) =>
        values.Any(v => v is not null) ? values.Sum(v => v ?? 0L) : null;

    private static IResult DatabaseFailure(Exception ex)
    {
        DashboardLog.LogOutput(DFLogLevel.ERROR, "CompletedTasks",
            $"Failed to load completed task usage ({ex.GetType().Name}).");
        return Results.Problem("Unable to load completed tasks.", statusCode: StatusCodes.Status500InternalServerError);
    }
}
