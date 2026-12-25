using System.Text.RegularExpressions;
using AiDashboard.Projects;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record ManagerProjectRequest(string? ProjectKey, string? JiraProjectKey, string? TargetRepositoryUrl, bool AutoMerge = false,
    string? WebsiteUrl = null, bool ReviewEnabled = true, bool SubTaskReviewEnabled = false);

// CRUD of the manager_projects table (project_key identity, optional jira_project_key; the key can be renamed while the system is paused). Listing is public (non-secret); writes require a session.
public static partial class ManagerProjectEndpoints
{
    public const int MaxUrlLength = 2048;
    public const int MaxWebsiteUrlLength = 512;

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,63}$")]
    private static partial Regex KeyPattern();

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/projects", List);
        app.MapPost("/api/settings/projects", Create).RequireAuthorization();
        app.MapPut("/api/settings/projects/{id:long}", Update).RequireAuthorization();
        app.MapDelete("/api/settings/projects/{id:long}", Delete).RequireAuthorization();
    }

    public static IResult List(IManagerProjectRepository repository) =>
        Run("Loading projects", () => Results.Ok(repository.List()));

    public static IResult Create(IManagerProjectRepository repository, ManagerProjectRequest? request) =>
        Validate(request, out var key, out var jiraKey, out var url, out var websiteUrl) ??
        Run("Creating project", () => ToResult(repository.Create(key, jiraKey, url, request!.AutoMerge, request.ReviewEnabled, request.ReviewEnabled && request.SubTaskReviewEnabled, websiteUrl), created: true));

    public static IResult Update(IManagerProjectRepository repository, long id, ManagerProjectRequest? request) =>
        Validate(request, out var key, out var jiraKey, out var url, out var websiteUrl) ??
        Run("Updating project", () => ToResult(repository.Update(id, key, jiraKey, url, request!.AutoMerge, request.ReviewEnabled, request.ReviewEnabled && request.SubTaskReviewEnabled, websiteUrl)));

    public static IResult Delete(IManagerProjectRepository repository, long id) =>
        Run("Deleting project", () => ToResult(repository.Delete(id), noContent: true));

    private static IResult? Validate(ManagerProjectRequest? request, out string key, out string? jiraKey, out string url,
        out string? websiteUrl)
    {
        var rawJiraKey = (request?.JiraProjectKey ?? string.Empty).Trim().ToUpperInvariant();
        key = (request?.ProjectKey ?? string.Empty).Trim().ToUpperInvariant();
        if (key.Length == 0)
        {
            // Legacy contract: clients that only send jiraProjectKey use it as the project key too.
            key = rawJiraKey;
        }

        jiraKey = rawJiraKey.Length == 0 ? null : rawJiraKey;
        websiteUrl = null;
        url = (request?.TargetRepositoryUrl ?? string.Empty).Trim();
        if (!KeyPattern().IsMatch(key))
        {
            return Results.BadRequest(new
            {
                error = "The project key must start with a letter and contain only letters, digits and underscores (max 64)."
            });
        }

        if (jiraKey is not null && !KeyPattern().IsMatch(jiraKey))
        {
            return Results.BadRequest(new
            {
                error = "The Jira project key must be empty or start with a letter and contain only letters, digits and underscores (max 64)."
            });
        }

        if (url.Length > MaxUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrEmpty(uri.Host) ||
            url.Any(char.IsControl) || url.Any(char.IsWhiteSpace))
        {
            return Results.BadRequest(new
            {
                error = $"The repository URL must be an absolute https:// URL without credentials (max {MaxUrlLength} characters)."
            });
        }

        var rawWebsite = (request?.WebsiteUrl ?? string.Empty).Trim();
        if (rawWebsite.Length > 0)
        {
            if (rawWebsite.Length > MaxWebsiteUrlLength || !Uri.TryCreate(rawWebsite, UriKind.Absolute, out var site) ||
                (site.Scheme != Uri.UriSchemeHttp && site.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrEmpty(site.Host) || !string.IsNullOrEmpty(site.UserInfo) ||
                rawWebsite.Any(char.IsControl) || rawWebsite.Any(char.IsWhiteSpace))
            {
                return Results.BadRequest(new
                {
                    error = "The website URL must be empty or an absolute http:// or https:// URL without credentials (max 512 characters)."
                });
            }

            websiteUrl = rawWebsite;
        }

        return null;
    }

    private static IResult ToResult(ProjectWriteResult result, bool created = false, bool noContent = false) =>
        result.Status switch
        {
            ProjectWriteStatus.NotFound => Results.NotFound(new { error = "Project not found." }),
            ProjectWriteStatus.Duplicate => Results.Conflict(new { error = "A project with this project key already exists." }),
            ProjectWriteStatus.Busy => Results.Conflict(new { error = "Pause the system and wait for running tasks to finish before renaming the project." }),
            ProjectWriteStatus.Referenced => Results.Conflict(new
            {
                error = "The project still has plans; remove them first."
            }),
            _ when noContent => Results.NoContent(),
            _ when created => Results.Created($"/api/settings/projects/{result.Project!.Id}", result.Project),
            _ => Results.Ok(result.Project)
        };

    private static IResult Run(string action, Func<IResult> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"{action} failed ({ex.GetType().Name}).");
            return Results.Json(new { error = $"{action} failed." }, statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
