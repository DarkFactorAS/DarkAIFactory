using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record JiraEditRequest(string? Summary, string? Description);

public interface IJiraIssueEditClient
{
    Task UpdateSummaryAndDescriptionAsync(
        string issueKey, string summary, string description, CancellationToken cancellationToken);
}

// Overwrites the summary and description of a Jira issue; the description is written as plain-text ADF paragraphs.
public sealed class JiraIssueEditClient : IJiraIssueEditClient
{
    private readonly HttpClient _httpClient;

    public JiraIssueEditClient(IntegrationSettings settings, HttpClient httpClient)
    {
        _httpClient = httpClient;
        if (Uri.TryCreate(settings.Jira.JiraBaseUrl, UriKind.Absolute, out var baseUrl))
        {
            _httpClient.BaseAddress = baseUrl;
        }

        var credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{settings.Jira.JiraEmail}:{settings.Jira.JiraApiToken}"));
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiDashboard/1.0");
    }

    public static string BuildBody(string summary, string description) =>
        JsonSerializer.Serialize(new
        {
            fields = new { summary, description = JiraCommentClient.BuildAdf(description) }
        });

    public async Task UpdateSummaryAndDescriptionAsync(
        string issueKey, string summary, string description, CancellationToken cancellationToken)
    {
        using var content = new StringContent(BuildBody(summary, description), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PutAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

public static partial class JiraEditEndpoint
{
    public const int MaxSummaryLength = 255;
    public const int MaxDescriptionLength = 32767;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*-[0-9]+$")]
    private static partial Regex KeyPattern();

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/tasks/{key}", HandleAsync).RequireAuthorization();

    public static string? Validate(string key, JiraEditRequest? request)
    {
        if (!KeyPattern().IsMatch(key))
        {
            return "key must be a valid Jira issue key.";
        }

        var summary = request?.Summary?.Trim();
        if (string.IsNullOrEmpty(summary) || summary.Length > MaxSummaryLength ||
            summary.Contains('\n') || summary.Contains('\r'))
        {
            return $"summary is required, must be a single line and at most {MaxSummaryLength} characters.";
        }

        if ((request!.Description?.Trim().Length ?? 0) > MaxDescriptionLength)
        {
            return $"description must be at most {MaxDescriptionLength} characters.";
        }

        return null;
    }

    public static async Task<IResult> HandleAsync(
        IJiraIssueEditClient client, IActiveAiTaskService activeTasks,
        string key, JiraEditRequest? request, CancellationToken cancellationToken)
    {
        var error = Validate(key, request);
        if (error is not null)
        {
            return Results.BadRequest(new { error });
        }

        try
        {
            if (!(await activeTasks.GetActiveAsync(cancellationToken))
                    .Any(task => string.Equals(task.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await client.UpdateSummaryAndDescriptionAsync(
                key, request!.Summary!.Trim(), request.Description?.Trim() ?? "", cancellationToken);
            return Results.Ok(new { key });
        }
        catch (Exception ex) when (
            ex is HttpRequestException or InvalidOperationException or InvalidDataException or
                JsonException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "JiraEdit", ex.Message);
            return Results.Problem("Unable to update the task in Jira.", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
