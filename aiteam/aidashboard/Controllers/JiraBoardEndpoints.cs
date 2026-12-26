using AiDashboard.Agents;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Jira;

public sealed record JiraConnectRequest(string? TaskKey);

/// <summary>
/// The Jira issues of the configured projects on the board, connected to the AI tasks through <c>jira_key</c>. Only
/// active when the Jira connection is configured; the dashboard reads Jira but never writes to it. Import and connect
/// only change the database: they set the task's Jira key and mark the task as already synced, so the aiagent Jira
/// mirror does not overwrite the Jira issue until the task changes.
/// </summary>
public static class JiraBoardEndpoints
{
    public const int MaxIssues = 50;
    public const int MaxTitleLength = 255;
    private const int MaxFetchSize = 100;

    // One dashboard instance runs; this keeps two clicks from linking one Jira issue to two tasks.
    private static readonly SemaphoreSlim LinkLock = new(1, 1);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/jira/issues", ListAsync);
        app.MapPost("/api/jira/issues/{jiraKey}/import", ImportAsync).RequireAuthorization();
        app.MapPost("/api/jira/issues/{jiraKey}/connect", ConnectAsync).RequireAuthorization();
    }

    /// <summary>
    /// <c>{ enabled, baseUrl, issues: [{ key, summary, status, issueType, url, updated, task, projectKeys }] }</c>; <c>projectKeys</c> lists the dashboard
    /// projects (ordinal order) whose Jira key matches the issue's Jira project, ignoring case; only issues without
    /// a connected AI task are listed, so <c>task</c> is always null (kept for the JSON shape). The optional
    /// <c>hiddenProjects</c> query parameter (comma-separated dashboard project keys, case-insensitive) leaves out the Jira
    /// keys whose mapped projects are all hidden before the <see cref="MaxIssues"/> cap; <c>projectKeys</c> and the linked-task lookup
    /// still use the full mapping.
    /// </summary>
    public static async Task<IResult> ListAsync(
        IntegrationSettings settings, IJiraBoardClient jira, ITaskStore store, IAgentDefinitionRepository projects,
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "hiddenProjects")] string? hiddenProjects,
        CancellationToken cancellationToken)
    {
        if (!settings.Jira.IsConfigured)
        {
            return Results.Ok(new { enabled = false, baseUrl = (string?)null, issues = Array.Empty<object>() });
        }

        try
        {
            // Projects without a Jira key are skipped: there is nothing to fetch for them.
            var jiraKeys = projects.ListJiraProjectKeys();
            var hidden = (hiddenProjects ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var jiraProjectKeys = jiraKeys
                .Where(pair => !hidden.Contains(pair.Key))
                .Select(pair => pair.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (jiraProjectKeys.Count == 0)
            {
                return Results.Ok(new { enabled = true, baseUrl = settings.Jira.PublicBaseUrl!, issues = Array.Empty<object>() });
            }

            var linked = LinkedTasks(store, jiraKeys.Keys.ToList());
            // Connected issues are hidden, so fetch extra to still fill the list up to MaxIssues. The request size grows
            // stepwise but stays bounded (Jira caps a page at 100), however many tasks were ever linked.
            var issues = new List<JiraIssue>();
            for (var size = MaxIssues; ; size = Math.Min(size * 2, MaxFetchSize))
            {
                var fetched = await jira.GetOpenIssuesAsync(jiraProjectKeys, size, cancellationToken);
                issues = fetched.Where(issue => !linked.ContainsKey(issue.Key)).Take(MaxIssues).ToList();
                if (issues.Count >= MaxIssues || fetched.Count < size || size >= MaxFetchSize)
                {
                    break;
                }
            }

            var baseUrl = settings.Jira.PublicBaseUrl!;
            return Results.Ok(new
            {
                enabled = true,
                baseUrl,
                issues = issues.Select(issue => new
                {
                    key = issue.Key,
                    summary = issue.Summary,
                    status = issue.Status,
                    issueType = issue.IssueType,
                    url = BrowseUrl(baseUrl, issue.Key),
                    updated = issue.Updated,
                    task = (object?)null,
                    projectKeys = DashboardProjectKeys(jiraKeys, issue.Key)
                })
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            // Only the exception type: messages and URLs could carry credential material.
            DashboardLog.LogOutput(DFLogLevel.ERROR, "JiraBoard", $"Failed to load Jira issues ({ex.GetType().Name}).");
            return Results.Json(new { error = "Unable to load the Jira issues." }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Dashboard project keys mapped to the Jira project of the issue key (the part before the last '-'), sorted ordinally.</summary>
    private static string[] DashboardProjectKeys(IReadOnlyDictionary<string, string> jiraKeys, string issueKey)
    {
        var dash = issueKey.LastIndexOf('-');
        var prefix = dash < 0 ? issueKey : issueKey[..dash];
        return jiraKeys
            .Where(pair => string.Equals(pair.Value, prefix, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Creates an AI task from a Jira issue (title, description, the flow step whose Jira status matches).</summary>
    public static Task<IResult> ImportAsync(
        IntegrationSettings settings, IJiraBoardClient jira, ITaskStore store, IAgentDefinitionRepository projects,
        string jiraKey, CancellationToken cancellationToken) =>
        WithIssueAsync(settings, jira, projects, jiraKey, cancellationToken, async (issue, projectKey) =>
        {
            await LinkLock.WaitAsync(cancellationToken);
            try
            {
                if (LinkedTasks(store, [projectKey]).TryGetValue(issue.Key, out var existing))
                {
                    return Results.Conflict(new { error = $"The Jira issue is already connected to {existing.Key}.", taskKey = existing.Key });
                }

                var steps = store.GetSteps();
                var step = steps.FirstOrDefault(s => string.Equals(s.JiraStatus, issue.Status, StringComparison.OrdinalIgnoreCase))
                           ?? steps.FirstOrDefault(s => s.Key == TaskFlowSteps.Backlog)
                           ?? steps.First(s => s.IsInitial);
                var title = issue.Summary.Trim() is { Length: > 0 } summary ? summary : issue.Key;
                var task = store.CreateLinkedToJira(new NewWorkTask(
                    projectKey, title.Length > MaxTitleLength ? title[..MaxTitleLength] : title, issue.Description, step.Key),
                    issue.Key);
                return Results.Created($"/api/agent-tasks/{task.Key}", new { taskKey = task.Key, jiraKey = issue.Key, step = step.Key });
            }
            finally
            {
                LinkLock.Release();
            }
        });

    /// <summary>Connects an existing AI task without a Jira key to a Jira issue that has no AI task yet.</summary>
    public static Task<IResult> ConnectAsync(
        IntegrationSettings settings, IJiraBoardClient jira, ITaskStore store, IAgentDefinitionRepository projects,
        string jiraKey, JiraConnectRequest? request, CancellationToken cancellationToken)
    {
        if (request?.TaskKey is not { } taskKey || !TaskKeys.IsValid(taskKey))
        {
            return Task.FromResult(Results.BadRequest(new { error = "taskKey must be a valid task key." }));
        }

        return WithIssueAsync(settings, jira, projects, jiraKey, cancellationToken, async (issue, issueProjectKey) =>
        {
            await LinkLock.WaitAsync(cancellationToken);
            try
            {
                var projectKeys = projects.ListProjectKeys();
                if (store.Find(taskKey) is not { } task ||
                    !projectKeys.Contains(task.ProjectKey, StringComparer.OrdinalIgnoreCase))
                {
                    return Results.NotFound(new { error = "The AI task does not exist." });
                }

                if (!string.Equals(task.ProjectKey, issueProjectKey, StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new { error = "The Jira issue and AI task must belong to the same project." });
                }

                if (task.JiraKey is not null)
                {
                    return Results.Conflict(new { error = $"{task.Key} is already connected to {task.JiraKey}." });
                }

                if (LinkedTasks(store, projectKeys).TryGetValue(issue.Key, out var existing))
                {
                    return Results.Conflict(new { error = $"The Jira issue is already connected to {existing.Key}." });
                }

                Link(store, task, issue.Key, store.GetSteps().FirstOrDefault(s => s.Key == task.StepKey));
                return Results.Ok(new { taskKey = task.Key, jiraKey = issue.Key });
            }
            finally
            {
                LinkLock.Release();
            }
        });
    }

    public static string BrowseUrl(string baseUrl, string key) => $"{baseUrl}/browse/{Uri.EscapeDataString(key)}";

    // Connecting an existing task must import Jira's labels before mirroring can write local flags back to Jira.
    private static void Link(ITaskStore store, WorkTask task, string jiraKey, TaskFlowStep? step)
    {
        var baselineHash = TaskMirrorHash.Compute(task with { Flags = [] }, step?.JiraStatus);
        if (!store.SetJiraKeyPendingLabelSync(task.Id, jiraKey, baselineHash))
        {
            throw new InvalidOperationException("The task was connected to another Jira issue meanwhile.");
        }
    }

    private static Dictionary<string, WorkTask> LinkedTasks(ITaskStore store, IReadOnlyCollection<string> projectKeys) =>
        store.Search(new TaskQuery(projectKeys))
            .Where(task => task.JiraKey is not null)
            .GroupBy(task => task.JiraKey!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderBy(task => task.Id).First(), StringComparer.OrdinalIgnoreCase);

    private static async Task<IResult> WithIssueAsync(
        IntegrationSettings settings, IJiraBoardClient jira, IAgentDefinitionRepository projects, string jiraKey,
        CancellationToken cancellationToken, Func<JiraIssue, string, Task<IResult>> action)
    {
        if (!settings.Jira.IsConfigured)
        {
            return Results.NotFound(new { error = "Jira is not configured." });
        }

        if (!TaskKeys.IsValid(jiraKey))
        {
            return Results.BadRequest(new { error = "jiraKey must be a valid Jira issue key." });
        }

        try
        {
            var issue = await jira.GetIssueAsync(jiraKey, cancellationToken);
            var matches = issue is null
                ? []
                : projects.ListJiraProjectKeys()
                    .Where(pair => string.Equals(pair.Value, issue.ProjectKey, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key).Take(2).ToList();
            if (issue is null || matches.Count == 0)
            {
                return Results.NotFound(new { error = "The Jira issue does not exist in a configured project." });
            }

            if (matches.Count > 1)
            {
                return Results.Conflict(new { error = $"Jira project {issue.ProjectKey} is mapped to more than one project; the target project is ambiguous." });
            }

            return await action(issue, matches[0]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "JiraBoard", $"Jira request failed ({ex.GetType().Name}).");
            return Results.Json(new { error = "Unable to reach Jira." }, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
