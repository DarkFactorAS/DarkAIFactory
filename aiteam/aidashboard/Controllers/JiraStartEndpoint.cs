using System.Text.Json;
using System.Text.RegularExpressions;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

// Starts a Backlog task: moves the issue to the configured "Selected for Development" status.
public static partial class JiraStartEndpoint
{
    public const string BacklogStatus = "Backlog";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*-[0-9]+$")]
    private static partial Regex KeyPattern();

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/tasks/{key}/start", HandleAsync).RequireAuthorization();

    public static async Task<IResult> HandleAsync(
        IJiraLabelClient client, IActiveAiTaskService activeTasks, IntegrationSettings settings,
        string key, CancellationToken cancellationToken)
    {
        if (!KeyPattern().IsMatch(key))
        {
            return Results.BadRequest(new { error = "key must be a valid Jira issue key." });
        }

        try
        {
            var task = (await activeTasks.GetActiveAsync(cancellationToken))
                .FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));
            if (task is null)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!string.Equals(task.Status?.Trim(), BacklogStatus, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = "The task is not in Backlog." });
            }

            await client.TransitionToStatusAsync(task.Key, settings.Jira.JiraStatusName, cancellationToken);
            return Results.Ok(new { key = task.Key });
        }
        catch (Exception ex) when (
            ex is HttpRequestException or InvalidOperationException or InvalidDataException or
                JsonException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "JiraStart", ex.Message);
            return Results.Problem("Unable to start the task in Jira.", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
