using AiDashboard.Agents;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record AgentTaskRequest(
    string? ProjectKey, string? Title, string? Description, string? Step = null, string? Mode = null);

public sealed record AgentTaskEditRequest(string? Title, string? Description);

public sealed record AgentSubtaskRequest(string? Title, string? Description);

/// <summary>
/// Creates and lists tasks. A new task gets its key (PROJECT-n) and enters the flow at the initial step (or the given
/// step); the agents pick it up from there. Jira is not involved. A sparring task (<c>mode: "sparring"</c>) starts in
/// the Backlog with the sparring and tech discussion flags, so Planning discusses it instead of triaging it.
/// </summary>
public static class AgentTaskEndpoints
{
    public const int MaxProjectKeyLength = 64;
    public const int MaxTitleLength = 255;
    public const int MaxDescriptionLength = 20000;
    public const int MaxListCount = 200;

    public const string TaskMode = "task";
    public const string SparringMode = "sparring";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/agent-tasks", List);
        app.MapGet("/api/agent-tasks/{key}", Get);
        app.MapPost("/api/agent-tasks", Create).RequireAuthorization();
        app.MapPut("/api/agent-tasks/{key}", Edit).RequireAuthorization();
        app.MapPatch("/api/agent-tasks/{key}", Edit).RequireAuthorization();
        app.MapPost("/api/agent-tasks/{key}/subtasks", CreateSubtask).RequireAuthorization();
    }

    public static IResult List(ITaskStore store, IAgentDefinitionRepository projects, string? step = null, string? project = null,
        IntegrationSettings? settings = null) =>
        Guard(() =>
        {
            var keys = projects.ListProjectKeys()
                .Where(key => project is null || string.Equals(key, project, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var tasks = store.Search(new TaskQuery(keys)
            {
                Steps = string.IsNullOrWhiteSpace(step) ? [] : [step.Trim()],
                Order = TaskOrder.UpdatedDescending,
                Limit = MaxListCount
            });
            var stuck = StuckFor(store, projects, settings);
            // Children are loaded unfiltered (not from the step-filtered, limited page) so stuck state is accurate.
            var parentKeys = tasks.Select(task => task.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var children = parentKeys.Count == 0
                ? Array.Empty<WorkTask>().ToLookup(child => string.Empty, StringComparer.OrdinalIgnoreCase)
                : store.Search(new TaskQuery(keys))
                    .Where(child => child.IsSubTask && child.ParentKey is { } parent && parentKeys.Contains(parent))
                    .ToLookup(child => child.ParentKey!, StringComparer.OrdinalIgnoreCase);
            return Results.Ok(tasks.Select(task => ToDto(task, stuck, children[task.Key].ToList())));
        });

    // Null without settings, so callers that do not know the threshold report nothing as stuck.
    private static StuckContext? StuckFor(ITaskStore store, IAgentDefinitionRepository projects, IntegrationSettings? settings) =>
        settings is null
            ? null
            : StuckContext.Create(settings, projects.List(), DateTime.UtcNow, store.GetSteps());

    public static IResult Get(ITaskStore store, IAgentDefinitionRepository projects, string key,
        IntegrationSettings? settings = null, ITaskPullRequestRepository? pullRequests = null) =>
        Guard(() => TaskKeys.IsValid(key) && store.Find(key) is { } task && InScope(projects, task.ProjectKey)
            ? Results.Ok(WithSubtasks(store, projects, task, StuckFor(store, projects, settings), pullRequests))
            : Results.NotFound());

    // The task DTO plus its subtasks (same shape as the board's ActiveAiSubtask), so the task dialog can link them.
    private static object WithSubtasks(ITaskStore store, IAgentDefinitionRepository projects, WorkTask task,
        StuckContext? stuck, ITaskPullRequestRepository? pullRequests)
    {
        var steps = store.GetSteps();
        // Subtasks live in the parent's project, so only that project is searched instead of every configured one.
        var children = store.Search(TaskQuery.ForProject(task.ProjectKey))
                .Where(child => child.IsSubTask && string.Equals(child.ParentKey, task.Key, StringComparison.OrdinalIgnoreCase))
                .OrderBy(child => child.Key, Comparer<string>.Create(ActiveAiTaskService.CompareKeys))
                .ToList();
        var subtasks = children.Select(child => ActiveAiTaskService.ToSubtask(child, steps, stuck)).ToList();
        var stuckSince = stuck?.Since(task, children);
        return new
        {
            id = task.Id, key = task.Key, projectKey = task.ProjectKey, title = task.Title, description = task.Description,
            step = task.StepKey, issueType = task.IssueType, parentKey = task.ParentKey, flags = task.Flags,
            blockers = task.Blockers.Select(blocker => blocker.Key), jiraKey = task.JiraKey, created = task.Created,
            updated = task.Updated, waitingSince = ActiveAiTaskService.FormatWaitingSince(task.WaitingSince),
            stuck = stuckSince is not null, stuckSince = ActiveAiTaskService.FormatWaitingSince(stuckSince), subtasks,
            pullRequests = LoadPullRequests(pullRequests, string.IsNullOrWhiteSpace(task.JiraKey) ? task.Key : task.JiraKey)
        };
    }

    // The task detail must load without its pull requests, so a read failure only logs and returns none.
    private static IReadOnlyList<TaskPullRequestDto> LoadPullRequests(ITaskPullRequestRepository? repository, string key)
    {
        if (repository is null)
        {
            return [];
        }

        try
        {
            return repository.ListForTask(key).Select(TaskPullRequestLinks.ToDto).ToList();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.WARNING, "AgentTasks",
                $"Pull requests for {key} could not be loaded ({ex.GetType().Name}).");
            return [];
        }
    }

    public static IResult Create(ITaskStore store, IAgentDefinitionRepository projects, AgentTaskRequest? request)
    {
        var error = Validate(request);
        if (error is not null)
        {
            return Results.BadRequest(new { error });
        }

        return Guard(() =>
        {
            if (ResolveProject(projects, request!.ProjectKey!) is not { } projectKey)
            {
                return Results.BadRequest(new { error = UnknownProjectMessage });
            }

            var sparring = NormalizeMode(request.Mode) == SparringMode;
            var requestedStep = request.Step?.Trim();
            if (requestedStep is { Length: > 0 } step &&
                !store.GetSteps().Any(candidate => string.Equals(candidate.Key, step, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.BadRequest(new { error = "step must be one of the flow steps." });
            }

            // The store redirects a ToDo step to Backlog on creation, so step=ToDo still returns 201.
            var task = store.Create(new NewWorkTask(
                projectKey, request.Title!.Trim(), request.Description!.Trim(),
                sparring ? TaskFlowSteps.Backlog : string.IsNullOrWhiteSpace(requestedStep) ? null : requestedStep));
            if (sparring)
            {
                store.AddFlag(task.Key, SparringFlags.Sparring);
                // The tech discussion flag makes Planning open the discussion from the description.
                store.AddFlag(task.Key, SparringFlags.TechDiscussion);
                task = store.Find(task.Key) ?? task;
            }

            return Results.Created($"/api/agent-tasks/{task.Key}", ToDto(task));
        });
    }

    public static IResult CreateSubtask(ITaskStore store, IAgentDefinitionRepository projects, string key, AgentSubtaskRequest? request)
    {
        var error = ValidateEditableFields(request?.Title, request?.Description);
        if (error is not null)
        {
            return Results.BadRequest(new { error });
        }

        return Guard(() =>
        {
            if (!TaskKeys.IsValid(key) || store.Find(key) is not { } parent || !InScope(projects, parent.ProjectKey))
            {
                return Results.NotFound();
            }

            if (parent.IsSubTask)
            {
                return Results.BadRequest(new { error = "A subtask cannot have subtasks." });
            }

            if (!string.IsNullOrWhiteSpace(parent.JiraKey))
            {
                return Results.BadRequest(new { error = "Subtasks can only be added to tasks in the dashboard's local store." });
            }

            // Backlog: Planning triages the new subtask first.
            var task = store.Create(new NewWorkTask(parent.ProjectKey, request!.Title!.Trim(), request.Description!.Trim(),
                TaskFlowSteps.Backlog, TaskIssueTypes.SubTask, parent.Key));
            return Results.Created($"/api/agent-tasks/{task.Key}", ToDto(task));
        });
    }

    public static IResult Edit(ITaskStore store, IAgentDefinitionRepository projects, string key, AgentTaskEditRequest? request)
    {
        var error = ValidateEditableFields(request?.Title, request?.Description);
        if (error is not null)
        {
            return Results.BadRequest(new { error });
        }

        return Guard(() =>
        {
            if (!TaskKeys.IsValid(key) || store.Find(key) is not { } task || !InScope(projects, task.ProjectKey))
            {
                return Results.NotFound();
            }

            store.Update(task.Key, request!.Title!.Trim(), request.Description!.Trim());
            return Results.Ok(ToDto(store.Find(task.Key)!));
        });
    }

    private const string UnknownProjectMessage = "projectKey must be one of the configured projects.";

    // Returns the configured spelling of the key, or null when it is not a configured project.
    private static string? ResolveProject(IAgentDefinitionRepository projects, string projectKey) =>
        projects.ListProjectKeys().FirstOrDefault(k => string.Equals(k, projectKey.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool InScope(IAgentDefinitionRepository projects, string projectKey) =>
        ResolveProject(projects, projectKey) is not null;

    public static string? Validate(AgentTaskRequest? request)
    {
        if (request is null)
        {
            return "A request body is required.";
        }

        if (string.IsNullOrWhiteSpace(request.ProjectKey) || request.ProjectKey.Trim().Length > MaxProjectKeyLength)
        {
            return $"projectKey is required and must be at most {MaxProjectKeyLength} characters.";
        }

        if (NormalizeMode(request.Mode) is null)
        {
            return $"mode must be '{TaskMode}' or '{SparringMode}'.";
        }

        return ValidateEditableFields(request.Title, request.Description);
    }

    // Missing mode means "task"; returns null for an unknown value.
    private static string? NormalizeMode(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? TaskMode
        : mode.Trim().ToLowerInvariant() is var m && (m == TaskMode || m == SparringMode) ? m
        : null;

    private static string? ValidateEditableFields(string? title, string? description)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > MaxTitleLength)
        {
            return $"title is required and must be at most {MaxTitleLength} characters.";
        }

        if (string.IsNullOrWhiteSpace(description) || description.Trim().Length > MaxDescriptionLength)
        {
            return $"description is required and must be at most {MaxDescriptionLength} characters.";
        }

        return null;
    }

    private static object ToDto(WorkTask task) => ToDto(task, null, []);

    private static object ToDto(WorkTask task, StuckContext? stuck, IReadOnlyCollection<WorkTask> subtasks) => new
    {
        id = task.Id,
        key = task.Key,
        projectKey = task.ProjectKey,
        title = task.Title,
        description = task.Description,
        step = task.StepKey,
        issueType = task.IssueType,
        parentKey = task.ParentKey,
        flags = task.Flags,
        blockers = task.Blockers.Select(blocker => blocker.Key),
        jiraKey = task.JiraKey,
        created = task.Created,
        updated = task.Updated,
        waitingSince = ActiveAiTaskService.FormatWaitingSince(task.WaitingSince),
        stuck = stuck?.Since(task, subtasks) is not null,
        stuckSince = ActiveAiTaskService.FormatWaitingSince(stuck?.Since(task, subtasks))
    };

    private static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "AgentTasks", $"Agent task request failed ({ex.GetType().Name}).");
            return Results.Json(new { error = "Unable to process the agent task request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
