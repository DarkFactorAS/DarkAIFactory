using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record FlowStepRequest(
    string? Name, string? Description, int? SortOrder, string? Category, bool? IsInitial, string? JiraStatus,
    string? AutoAdvanceTo, string? AutoAdvanceWhen);

public sealed record FlagRequest(string? Name, string? Description);

/// <summary>
/// The flow (task_flow_steps) and the flags (task_flags) of the task system. Reads are public, changes need a login.
/// System steps and flags (the ones the agents rely on) can be renamed and reconfigured but not deleted; a step that
/// still holds tasks and a flag still set on a task cannot be deleted either.
/// </summary>
public static class TaskFlowEndpoints
{
    public const int MaxNameLength = 255;
    public const int MaxDescriptionLength = 1000;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/flow/steps", ListSteps);
        app.MapPut("/api/flow/steps/{key}", SaveStep).RequireAuthorization();
        app.MapDelete("/api/flow/steps/{key}", DeleteStep).RequireAuthorization();
        app.MapGet("/api/flow/flags", ListFlags);
        app.MapPut("/api/flow/flags/{key}", SaveFlag).RequireAuthorization();
        app.MapDelete("/api/flow/flags/{key}", DeleteFlag).RequireAuthorization();
    }

    public static IResult ListSteps(ITaskStore store) => Guard(() => Results.Ok(store.GetSteps().Select(ToDto)));

    public static IResult ListFlags(ITaskStore store) => Guard(() => Results.Ok(store.GetFlags().Select(flag => new
    {
        key = flag.Key, name = flag.Name, description = flag.Description, isSystem = flag.IsSystem
    })));

    public static string? ValidateStep(string key, FlowStepRequest? request, IReadOnlyList<TaskFlowStep> steps)
    {
        if (!TaskKeys.IsValidStepKey(key))
        {
            return "key must start with a letter and contain only letters, digits and underscores (at most 64).";
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > MaxNameLength)
        {
            return $"name is required and must be at most {MaxNameLength} characters.";
        }

        if ((request.Description?.Length ?? 0) > MaxDescriptionLength || (request.JiraStatus?.Trim().Length ?? 0) > MaxNameLength)
        {
            return "description or jiraStatus is too long.";
        }

        if (request.Category is not null &&
            (!Enum.TryParse<TaskStepCategory>(request.Category, true, out var category) || !Enum.IsDefined(category)))
        {
            return "category must be ToDo, InProgress or Done.";
        }

        var hasTarget = !string.IsNullOrWhiteSpace(request.AutoAdvanceTo);
        var hasWhen = !string.IsNullOrWhiteSpace(request.AutoAdvanceWhen);
        if (hasTarget != hasWhen)
        {
            return "autoAdvanceTo and autoAdvanceWhen must be set together.";
        }

        if (hasWhen &&
            (!Enum.TryParse<TaskAutoAdvance>(request.AutoAdvanceWhen, true, out var when) || !Enum.IsDefined(when)))
        {
            return "autoAdvanceWhen must be BlockersDone or PullRequestsMerged.";
        }

        if (hasTarget && (request.AutoAdvanceTo!.Trim() == key ||
                          !steps.Any(step => step.Key == request.AutoAdvanceTo.Trim())))
        {
            return "autoAdvanceTo must be another existing step.";
        }

        return null;
    }

    public static IResult SaveStep(ITaskStore store, string key, FlowStepRequest? request) => Guard(() =>
    {
        var steps = store.GetSteps();
        var error = ValidateStep(key, request, steps);
        if (error is not null)
        {
            return Results.BadRequest(new { error });
        }

        var existing = steps.FirstOrDefault(step => step.Key == key);
        var category = request!.Category is null
            ? existing?.Category ?? TaskStepCategory.ToDo
            : Enum.Parse<TaskStepCategory>(request.Category, true);
        if (existing?.IsSystem == true && existing.Category != category)
        {
            return Results.BadRequest(new { error = "The category of a system step cannot change." });
        }

        if (existing?.IsInitial == true && request.IsInitial == false)
        {
            return Results.BadRequest(new { error = "Make another step the initial step instead." });
        }

        var step = new TaskFlowStep(
            key, request.Name!.Trim(), request.Description?.Trim() ?? string.Empty,
            request.SortOrder ?? existing?.SortOrder ?? (steps.Count == 0 ? 10 : steps.Max(s => s.SortOrder) + 10),
            category, request.IsInitial ?? existing?.IsInitial ?? false, existing?.IsSystem ?? false,
            string.IsNullOrWhiteSpace(request.JiraStatus) ? null : request.JiraStatus.Trim(),
            string.IsNullOrWhiteSpace(request.AutoAdvanceTo) ? null : request.AutoAdvanceTo.Trim(),
            string.IsNullOrWhiteSpace(request.AutoAdvanceWhen) ? null : Enum.Parse<TaskAutoAdvance>(request.AutoAdvanceWhen, true));
        store.SaveStep(step);
        return Results.Ok(ToDto(step));
    });

    public static IResult DeleteStep(ITaskStore store, string key) => Guard(() =>
        store.DeleteStep(key)
            ? Results.NoContent()
            : store.GetSteps().Any(step => step.Key == key)
                ? Results.Conflict(new { error = "System steps and steps that still hold tasks cannot be deleted." })
                : Results.NotFound());

    public static IResult SaveFlag(ITaskStore store, string key, FlagRequest? request) => Guard(() =>
    {
        if (!TaskKeys.IsValidFlagKey(key))
        {
            return Results.BadRequest(new { error = "key may contain only letters, digits, '.', '_' and '-' (at most 64)." });
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > MaxNameLength ||
            (request.Description?.Length ?? 0) > MaxDescriptionLength)
        {
            return Results.BadRequest(new { error = $"name is required and must be at most {MaxNameLength} characters." });
        }

        var flag = new TaskFlag(key, request.Name.Trim(), request.Description?.Trim() ?? string.Empty, false);
        store.SaveFlag(flag);
        return Results.Ok(new { key = flag.Key, name = flag.Name, description = flag.Description });
    });

    public static IResult DeleteFlag(ITaskStore store, string key) => Guard(() =>
        store.DeleteFlag(key)
            ? Results.NoContent()
            : store.GetFlags().Any(flag => flag.Key == key)
                ? Results.Conflict(new { error = "System flags and flags still set on a task cannot be deleted." })
                : Results.NotFound());

    private static object ToDto(TaskFlowStep step) => new
    {
        key = step.Key,
        name = step.Name,
        description = step.Description,
        sortOrder = step.SortOrder,
        category = step.Category.ToString(),
        isInitial = step.IsInitial,
        isSystem = step.IsSystem,
        jiraStatus = step.JiraStatus,
        autoAdvanceTo = step.AutoAdvanceTo,
        autoAdvanceWhen = step.AutoAdvanceWhen?.ToString()
    };

    private static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "TaskFlow", $"Flow request failed ({ex.GetType().Name}).");
            return Results.Json(new { error = "Unable to process the flow request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
