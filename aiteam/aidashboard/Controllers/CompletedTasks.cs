using System.Globalization;
using System.Net.Http.Headers;
using AiDashboard.Tasks;
using System.Text;
using System.Text.Json;
using AiDashboard.Agents;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Stats;

/// <summary>One completed (Done) Jira issue that AI agents worked on, with its aggregated usage.</summary>
public sealed record CompletedTask(
    string Key, string Summary, DateTimeOffset CompletedAt, decimal? CostUsd,
    long? AiDurationMs, double? WallClockMs, IReadOnlyList<string> Agents, bool WontFix = false);

public sealed record DoneIssue(string Key, string Summary, DateTimeOffset CompletedAt, bool WontFix = false);

public interface IJiraDoneIssueClient
{
    // Done issues of the given projects, newest first (resolution date, then updated date).
    Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken,
        TimeSpan? window = null);
}

public sealed class JiraDoneIssueClient : IJiraDoneIssueClient, IDisposable
{
    public const string NewestFirst = "ORDER BY resolutiondate DESC, updated DESC";

    private readonly HttpClient _httpClient;

    public JiraDoneIssueClient(IntegrationSettings settings, HttpMessageHandler? handler = null)
    {
        var jira = settings.Jira;
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.BaseAddress = new Uri(jira.JiraBaseUrl);
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{jira.JiraEmail}:{jira.JiraApiToken}"));
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-Dashboard/1.0");
    }

    public async Task<IReadOnlyList<DoneIssue>> GetRecentDoneIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken,
        TimeSpan? window = null)
    {
        if (projectKeys.Count == 0)
        {
            return [];
        }

        // Same Done-category and project filter as the solved-by-project statistics.
        var baseJql = JiraSolvedClient.BuildJql(projectKeys);
        if (window is TimeSpan span)
        {
            // Built from a server-side constant, never user input.
            // Match DoneIssue.CompletedAt semantics: resolutiondate, falling back to updated when it is empty.
            // JQL gives AND precedence over OR, so the second branch needs no parentheses.
            var since = span.TotalHours >= 48 && span.TotalHours % 24 == 0
                ? $"-{((int)span.TotalDays).ToString(CultureInfo.InvariantCulture)}d"
                : $"-{((int)span.TotalHours).ToString(CultureInfo.InvariantCulture)}h";
            baseJql = $"({baseJql} AND resolutiondate is EMPTY AND updated >= {since}) OR " +
                      $"{baseJql} AND resolutiondate >= {since}";
        }

        var jql = $"{baseJql} {NewestFirst}";
        using var response = await _httpClient.GetAsync(
            $"/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}" +
            $"&fields=summary,resolutiondate,updated,labels&maxResults={maxResults}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var issues = new List<DoneIssue>();
        foreach (var issue in document.RootElement.GetProperty("issues").EnumerateArray())
        {
            var fields = issue.GetProperty("fields");
            var key = ReadString(issue, "key");
            if (key.Length == 0)
            {
                continue;
            }

            var completed = ReadDate(fields, "resolutiondate") ?? ReadDate(fields, "updated") ?? DateTimeOffset.MinValue;
            issues.Add(new DoneIssue(key, ReadString(fields, "summary"), completed, HasWontFixLabel(fields)));
        }

        return issues;
    }

    public void Dispose() => _httpClient.Dispose();

    private static bool HasWontFixLabel(JsonElement fields) =>
        fields.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array &&
        labels.EnumerateArray().Any(label =>
            label.ValueKind == JsonValueKind.String &&
            string.Equals(label.GetString(), JiraWontFixEndpoint.WontFixLabel, StringComparison.OrdinalIgnoreCase));

    private static string ReadString(JsonElement parent, string propertyName) =>
        parent.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static DateTimeOffset? ReadDate(JsonElement parent, string propertyName) =>
        DateTimeOffset.TryParse(
            ReadString(parent, propertyName), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : null;
}

public static class CompletedTasksEndpoint
{
    // Jira candidates fetched per poll; every candidate with agent runs inside the window is shown.
    public const int CandidateLimit = 50;
    public const int RecentDays = 7;
    public static readonly TimeSpan Last24Hours = TimeSpan.FromHours(24);
    public static readonly TimeSpan Last7Days = TimeSpan.FromDays(RecentDays);

    public static async Task<IResult> HandleAsync(
        IJiraDoneIssueClient jira,
        IAgentDefinitionRepository agents,
        ICompletedTaskRepository tasks,
        CancellationToken cancellationToken,
        string? range = null)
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
        }
        catch (Exception ex)
        {
            return DatabaseFailure(ex);
        }

        IReadOnlyList<DoneIssue> candidates;
        try
        {
            candidates = await jira.GetRecentDoneIssuesAsync(projectKeys, CandidateLimit, cancellationToken,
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
                $"Failed to load completed issues from Jira ({ex.GetType().Name}).");
            return Results.Json(
                new { error = "Unable to load completed tasks from Jira." },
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

        IReadOnlyList<IssueRunTotals> totals;
        try
        {
            totals = tasks.ListIssueTotals(candidates.Select(candidate => candidate.Key).ToList());
        }
        catch (Exception ex)
        {
            return DatabaseFailure(ex);
        }

        // MySQL collation is case-insensitive, so match keys the same way.
        var byKey = totals.ToDictionary(total => total.IssueKey, StringComparer.OrdinalIgnoreCase);
        var result = candidates
            .Where(candidate => byKey.ContainsKey(candidate.Key))
            .Take(CandidateLimit)
            .Select(candidate =>
            {
                var total = byKey[candidate.Key];
                return new CompletedTask(
                    candidate.Key, candidate.Summary, candidate.CompletedAt,
                    total.CostUsd, total.LlmDurationMs, total.WallClockMs, total.AgentNames,
                    candidate.WontFix);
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
