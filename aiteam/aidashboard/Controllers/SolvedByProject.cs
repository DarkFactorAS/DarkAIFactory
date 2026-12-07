using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AiDashboard.Agents;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Stats;

public sealed record SolvedByProject(string Project, int SolvedCount, int AiCount, int NonAiCount);

public sealed record SolvedIssue(string ProjectKey, bool IsAi);

public interface IJiraSolvedClient
{
    // Project key and AI flag (configured pickup or analyzed label) of every issue whose status category is Done.
    Task<IReadOnlyList<SolvedIssue>> GetSolvedIssuesAsync(IReadOnlyCollection<string> projectKeys, CancellationToken cancellationToken);
}

public sealed class JiraSolvedClient : IJiraSolvedClient, IDisposable
{
    public const string SolvedJql = "statusCategory = Done";
    private static readonly (string Agent, string CodeKey)[] AiWorkLabelKeys =
    [
        ("aiagent", "PickupLabel"),
        ("aiagent", "AnalyzedLabel"),
        ("aiagent", "PlannedLabel")
    ];

    private readonly Func<string, WorkflowLabels> _loadLabels;
    private readonly DashboardSettings _dashboard;
    private readonly IntegrationSettings _settings;
    private readonly HttpMessageHandler? _handler;
    private HttpClient? _httpClient;

    // The constructor must not throw: it runs during minimal-API parameter binding, outside the endpoint's
    // try/catch, so a bad Jira configuration would surface as a 500. The HTTP client is built on first use.
    public JiraSolvedClient(
        IntegrationSettings settings,
        Func<string, WorkflowLabels> loadLabels,
        HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _loadLabels = loadLabels;
        _dashboard = settings.Dashboard;
        _handler = handler;
    }

    private HttpClient GetHttpClient()
    {
        if (_httpClient is not null)
        {
            return _httpClient;
        }

        var jira = _settings.Jira;
        var client = _handler is null ? new HttpClient() : new HttpClient(_handler);
        try
        {
            client.BaseAddress = new Uri(jira.JiraBaseUrl);
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{jira.JiraEmail}:{jira.JiraApiToken}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-Dashboard/1.0");
        }
        catch
        {
            client.Dispose();
            throw;
        }

        return _httpClient = client;
    }

    public async Task<IReadOnlyList<SolvedIssue>> GetSolvedIssuesAsync(
        IReadOnlyCollection<string> projectKeys, CancellationToken cancellationToken)
    {
        if (projectKeys.Count == 0)
        {
            return [];
        }

        var issues = new List<SolvedIssue>();
        var configuredAiLabels = _dashboard.AiLabels;
        var aiLabels = configuredAiLabels.Count > 0
            ? configuredAiLabels.ToHashSet(StringComparer.Ordinal)
            : AiWorkLabelKeys
                .Select(item => _loadLabels(item.Agent).Get(item.CodeKey))
                .ToHashSet(StringComparer.Ordinal);
        var query = $"jql={Uri.EscapeDataString(BuildJql(projectKeys))}&fields=project,labels&maxResults=100";
        string? nextPageToken = null;
        do
        {
            var pageQuery = string.IsNullOrEmpty(nextPageToken)
                ? query
                : $"{query}&nextPageToken={Uri.EscapeDataString(nextPageToken)}";
            using var response = await GetHttpClient().GetAsync($"/rest/api/3/search/jql?{pageQuery}", cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            foreach (var issue in document.RootElement.GetProperty("issues").EnumerateArray())
            {
                var fields = issue.GetProperty("fields");
                var key = fields.GetProperty("project").GetProperty("key").GetString();
                if (!string.IsNullOrEmpty(key))
                {
                    issues.Add(new SolvedIssue(key, HasAiLabel(fields, aiLabels)));
                }
            }

            nextPageToken = document.RootElement.TryGetProperty("nextPageToken", out var token)
                ? token.GetString()
                : null;
        }
        while (!string.IsNullOrEmpty(nextPageToken));

        return issues;
    }

    public static string BuildJql(IEnumerable<string> projectKeys)
    {
        var quoted = projectKeys
            .Select(key => "\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        return $"{SolvedJql} AND project in ({string.Join(", ", quoted)})";
    }

    private static bool HasAiLabel(JsonElement fields, IReadOnlySet<string> aiLabels) =>
        fields.TryGetProperty("labels", out var labels)
        && labels.ValueKind == JsonValueKind.Array
        && labels.EnumerateArray().Any(label =>
            label.ValueKind == JsonValueKind.String
            && aiLabels.Contains(label.GetString() ?? ""));

    public void Dispose() => _httpClient?.Dispose();
}

public static class SolvedByProjectEndpoint
{
    public static async Task<IResult> HandleAsync(
        IJiraSolvedClient client, IAgentDefinitionRepository repository, CancellationToken cancellationToken)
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
            DFLogger.LogOutput(DFLogLevel.ERROR, "SolvedByProject",
                $"Failed to load solved issues from Jira ({ex.GetType().Name}).");
            return Results.Json(
                new { error = "Unable to load solved issue statistics from Jira." },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
