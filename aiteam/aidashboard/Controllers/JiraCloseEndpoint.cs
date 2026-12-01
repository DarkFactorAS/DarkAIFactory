using System.Text.Json;
using System.Text.RegularExpressions;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

// Closes a failed task: moves the issue to the Done status without adding the wontfix label.
public static partial class JiraCloseEndpoint
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*-[0-9]+$")]
    private static partial Regex KeyPattern();

    public const string CloseCommentText = "Closed from the AI Dashboard.";

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/tasks/{key}/close", HandleAsync).RequireAuthorization();

    public static async Task<IResult> HandleAsync(
        IJiraLabelClient client, IJiraCommentClient commentClient, IActiveAiTaskService activeTasks,
        IApprovalLabelSource labelSource, IntegrationSettings settings, string key, CancellationToken cancellationToken)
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

            var taskLabels = task.Labels ?? [];
            if (!taskLabels.Contains(labelSource.Get().FailureLabel, StringComparer.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = "The task has not failed." });
            }

            await client.TransitionToStatusAsync(task.Key, settings.Jira.JiraDoneStatus, cancellationToken);

            var commentAdded = true;
            try
            {
                await commentClient.AddCommentAsync(task.Key, CloseCommentText, cancellationToken);
            }
            catch (Exception ex) when (
                ex is HttpRequestException or InvalidOperationException or InvalidDataException or
                    JsonException or KeyNotFoundException ||
                ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                commentAdded = false;
                DFLogger.LogOutput(DFLogLevel.ERROR, "JiraClose", "Close comment failed: " + ex.Message);
            }

            return Results.Ok(new { key = task.Key, commentAdded });
        }
        catch (Exception ex) when (
            ex is HttpRequestException or InvalidOperationException or InvalidDataException or
                JsonException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "JiraClose", ex.Message);
            return Results.Problem("Unable to close the task in Jira.", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
