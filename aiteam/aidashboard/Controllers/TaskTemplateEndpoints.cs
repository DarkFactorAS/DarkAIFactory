using AiDashboard.Templates;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record TaskTemplateRequest(string? Name, string? Description, string? Mode);

// CRUD of the global task_templates table. Listing is public; writes require a session.
public static class TaskTemplateEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/task-templates", List);
        app.MapPost("/api/task-templates", Create).RequireAuthorization();
        app.MapPut("/api/task-templates/{id:long}", Update).RequireAuthorization();
        app.MapDelete("/api/task-templates/{id:long}", Delete).RequireAuthorization();
    }

    public static IResult List(ITaskTemplateRepository repository) =>
        Run("Loading templates", () => Results.Ok(repository.List()));

    public static IResult Create(ITaskTemplateRepository repository, TaskTemplateRequest? request) =>
        Validate(request, out var name, out var description, out var mode) ??
        Run("Creating template", () => ToResult(repository.Create(name, description, mode), created: true));

    public static IResult Update(ITaskTemplateRepository repository, long id, TaskTemplateRequest? request) =>
        Validate(request, out var name, out var description, out var mode) ??
        Run("Updating template", () => ToResult(repository.Update(id, name, description, mode)));

    public static IResult Delete(ITaskTemplateRepository repository, long id) =>
        Run("Deleting template", () => ToResult(repository.Delete(id), noContent: true));

    private static IResult? Validate(TaskTemplateRequest? request, out string name, out string description, out string mode)
    {
        name = (request?.Name ?? string.Empty).Trim();
        description = (request?.Description ?? string.Empty).Trim();
        mode = (request?.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (request is null)
        {
            return Results.BadRequest(new { error = "A request body is required." });
        }

        if (name.Length == 0 || name.Length > AgentTaskEndpoints.MaxTitleLength)
        {
            return Results.BadRequest(new { error = $"The name is required (max {AgentTaskEndpoints.MaxTitleLength} characters)." });
        }

        if (description.Length == 0 || description.Length > AgentTaskEndpoints.MaxDescriptionLength)
        {
            return Results.BadRequest(new
            {
                error = $"The description is required (max {AgentTaskEndpoints.MaxDescriptionLength} characters)."
            });
        }

        if (mode != AgentTaskEndpoints.TaskMode && mode != AgentTaskEndpoints.SparringMode)
        {
            return Results.BadRequest(new
            {
                error = $"The mode must be '{AgentTaskEndpoints.TaskMode}' or '{AgentTaskEndpoints.SparringMode}'."
            });
        }

        return null;
    }

    private static IResult ToResult(TemplateWriteResult result, bool created = false, bool noContent = false) =>
        result.Status switch
        {
            TemplateWriteStatus.NotFound => Results.NotFound(new { error = "Template not found." }),
            TemplateWriteStatus.Duplicate => Results.Conflict(new { error = "A template with this name already exists." }),
            _ when noContent => Results.NoContent(),
            _ when created => Results.Created($"/api/task-templates/{result.Template!.Id}", result.Template),
            _ => Results.Ok(result.Template)
        };

    private static IResult Run(string action, Func<IResult> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Templates", $"{action} failed ({ex.GetType().Name}).");
            return Results.Json(new { error = $"{action} failed." }, statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
