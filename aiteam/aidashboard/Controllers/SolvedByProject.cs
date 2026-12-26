using AiDashboard.Agents;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Stats;

public sealed record SolvedByProject(string Project, int SolvedCount, int AiCount, int NonAiCount);

public sealed record SolvedIssue(string ProjectKey, bool IsAi);

public interface ISolvedTaskSource
{
    // Project key and AI flag (configured AI flags, else the pickup/analyzed/planned flags) of every task in a Done step.
    Task<IReadOnlyList<SolvedIssue>> GetSolvedIssuesAsync(IReadOnlyCollection<string> projectKeys, CancellationToken cancellationToken);
}

/// <summary>Solved tasks from the task store: tasks whose flow step is in the Done category.</summary>
public sealed class TaskSolvedSource(ITaskStore store, DashboardSettings dashboard, Func<string, WorkflowLabels> loadLabels)
    : ISolvedTaskSource
{
    private static readonly (string Agent, string CodeKey)[] AiWorkLabelKeys =
    [
        ("aiagent", "PickupLabel"),
        ("aiagent", "AnalyzedLabel"),
        ("aiagent", "PlannedLabel")
    ];

    public Task<IReadOnlyList<SolvedIssue>> GetSolvedIssuesAsync(
        IReadOnlyCollection<string> projectKeys, CancellationToken cancellationToken)
    {
        if (projectKeys.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<SolvedIssue>>([]);
        }

        var aiLabels = dashboard.AiLabels.Count > 0
            ? dashboard.AiLabels.ToHashSet(StringComparer.Ordinal)
            : AiWorkLabelKeys.Select(item => TryGet(loadLabels(item.Agent), item.CodeKey))
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        var tasks = store.Search(new TaskQuery(projectKeys) { Categories = [TaskStepCategory.Done] });
        return Task.FromResult<IReadOnlyList<SolvedIssue>>(tasks
            .Select(task => new SolvedIssue(task.ProjectKey, task.Flags.Any(aiLabels.Contains)))
            .ToList());
    }

    private static string? TryGet(WorkflowLabels labels, string codeKey)
    {
        try
        {
            return labels.Get(codeKey);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

public static class SolvedByProjectEndpoint
{
    public static async Task<IResult> HandleAsync(
        ISolvedTaskSource client, IAgentDefinitionRepository repository, CancellationToken cancellationToken)
    {
        try
        {
            var projectKeys = repository.ListBuilderProjectKeys();
            var issues = await client.GetSolvedIssuesAsync(projectKeys, cancellationToken);
            var result = issues
                .GroupBy(issue => issue.ProjectKey, StringComparer.Ordinal)
                .Select(group => new SolvedByProject(group.Key, group.Count(), group.Count(i => i.IsAi), group.Count(i => !i.IsAi)))
                .OrderBy(item => item.Project, StringComparer.Ordinal)
                .ToList();
            return Results.Ok(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            // Log only the exception type; messages and URLs could carry credential material.
            DashboardLog.LogOutput(DFLogLevel.ERROR, "SolvedByProject",
                $"Failed to load solved tasks ({ex.GetType().Name}).");
            return Results.Json(
                new { error = "Unable to load solved task statistics." },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
