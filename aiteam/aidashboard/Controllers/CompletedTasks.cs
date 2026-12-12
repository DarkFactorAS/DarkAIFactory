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

/// <summary>Done tasks from the task store, ordered and filtered by when they entered a Done step.</summary>
public sealed class TaskDoneSource(ITaskStore store, TimeProvider? clock = null) : IDoneTaskSource
{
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
            // The store has no completion-time predicate: read newest-first in growing
            // limits and stop once a row older than the window appears, so only the
            // requested window (plus at most one doubling) is ever loaded.
            var limit = InitialWindowBatch;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                tasks = SearchDone(projectKeys, limit);
                var reachedOlder = tasks.Any(task => task.CompletedAt is null
                    || ToUtc(task.CompletedAt.Value) < since);
                if (tasks.Count < limit || reachedOlder)
                {
                    break;
                }

                limit *= 2;
            }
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

    public static async Task<IResult> HandleAsync(
        IDoneTaskSource jira,
        IAgentDefinitionRepository agents,
        ICompletedTaskRepository tasks,
        CancellationToken cancellationToken,
        string? range = null,
        string? projects = null)
    {
        if (range is not (null or "last24Hours" or "last7Days"))
        {
            return Results.BadRequest(new { error = "range must be 'last24Hours' or 'last7Days'." });
        }

        var window = range == "last7Days" ? Last7Days : Last24Hours;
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
            DFLogger.LogOutput(DFLogLevel.ERROR, "CompletedTasks",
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

    private static IResult DatabaseFailure(Exception ex)
    {
        DFLogger.LogOutput(DFLogLevel.ERROR, "CompletedTasks",
            $"Failed to load completed task usage ({ex.GetType().Name}).");
        return Results.Problem("Unable to load completed tasks.", statusCode: StatusCodes.Status500InternalServerError);
    }
}
