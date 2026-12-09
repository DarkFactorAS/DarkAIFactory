using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AiTeam.Configuration;

namespace AiDashboard.Jira;

/// <summary>A Jira issue as the board shows it.</summary>
public sealed record JiraIssue(
    string Key, string ProjectKey, string Summary, string Description, string Status, string IssueType,
    DateTimeOffset? Updated);

/// <summary>Read-only access to Jira for the board. The dashboard never writes to Jira; the aiagent mirror does.</summary>
public interface IJiraBoardClient
{
    /// <summary>The newest issues of the projects that are not in a Done status, most recently updated first.</summary>
    Task<IReadOnlyList<JiraIssue>> GetOpenIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken);

    /// <summary>One issue with its description as plain text, or null when Jira does not know it.</summary>
    Task<JiraIssue?> GetIssueAsync(string key, CancellationToken cancellationToken);
}

/// <summary>Used when Jira is not configured; the endpoints check the settings before calling it.</summary>
public sealed class DisabledJiraBoardClient : IJiraBoardClient
{
    public Task<IReadOnlyList<JiraIssue>> GetOpenIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JiraIssue>>([]);

    public Task<JiraIssue?> GetIssueAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<JiraIssue?>(null);
}

public sealed class JiraBoardClient : IJiraBoardClient
{
    private readonly HttpClient _httpClient;

    /// <summary>Only built when <see cref="JiraConnectionSettings.IsConfigured"/> is true.</summary>
    public JiraBoardClient(JiraConnectionSettings settings, HttpClient httpClient)
    {
        if (!settings.IsConfigured)
        {
            throw new InvalidOperationException("Jira is not configured.");
        }

        _httpClient = httpClient;
        _httpClient.BaseAddress = new Uri(settings.PublicBaseUrl! + "/");
        _httpClient.Timeout = TimeSpan.FromSeconds(20);
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.Email}:{settings.ApiToken}"));
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-Dashboard/1.0");
    }

    public static string BuildOpenIssuesJql(IEnumerable<string> projectKeys)
    {
        var quoted = projectKeys.Select(key => "\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        return $"project in ({string.Join(", ", quoted)}) AND statusCategory != Done ORDER BY updated DESC, key ASC";
    }

    public async Task<IReadOnlyList<JiraIssue>> GetOpenIssuesAsync(
        IReadOnlyCollection<string> projectKeys, int maxResults, CancellationToken cancellationToken)
    {
        if (projectKeys.Count == 0)
        {
            return [];
        }

        using var response = await _httpClient.GetAsync(
            $"rest/api/3/search/jql?jql={Uri.EscapeDataString(BuildOpenIssuesJql(projectKeys))}" +
            $"&fields=summary,status,issuetype,project,updated&maxResults={maxResults}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Array
            ? issues.EnumerateArray().Select(Parse).OfType<JiraIssue>().ToList()
            : [];
    }

    public async Task<JiraIssue?> GetIssueAsync(string key, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            $"rest/api/3/issue/{Uri.EscapeDataString(key)}?fields=summary,description,status,issuetype,project,updated",
            cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return Parse(document.RootElement);
    }

    internal static JiraIssue? Parse(JsonElement issue)
    {
        var key = String(issue, "key");
        if (key.Length == 0 || !issue.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var project = fields.TryGetProperty("project", out var p) ? String(p, "key") : string.Empty;
        var updated = DateTimeOffset.TryParse(String(fields, "updated"), out var parsed) ? parsed : (DateTimeOffset?)null;
        return new JiraIssue(
            key,
            project.Length > 0 ? project : key[..Math.Max(0, key.LastIndexOf('-'))],
            String(fields, "summary"),
            fields.TryGetProperty("description", out var description) ? AdfToText(description) : string.Empty,
            fields.TryGetProperty("status", out var status) ? String(status, "name") : string.Empty,
            fields.TryGetProperty("issuetype", out var type) ? String(type, "name") : string.Empty,
            updated);
    }

    /// <summary>Plain text of an Atlassian Document Format value: one line per paragraph, heading or list item.</summary>
    public static string AdfToText(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.String)
        {
            return node.GetString() ?? string.Empty;
        }

        var builder = new StringBuilder();
        Append(node, builder);
        return builder.ToString().Trim();
    }

    private static readonly HashSet<string> BlockTypes =
        ["paragraph", "heading", "listItem", "codeBlock", "blockquote", "rule", "tableRow"];

    private static void Append(JsonElement node, StringBuilder builder)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var type = String(node, "type");
        if (type == "text")
        {
            builder.Append(String(node, "text"));
            return;
        }

        if (type == "hardBreak")
        {
            builder.Append('\n');
            return;
        }

        if (node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in content.EnumerateArray())
            {
                Append(child, builder);
            }
        }

        if (BlockTypes.Contains(type) && builder.Length > 0 && builder[^1] != '\n')
        {
            builder.Append('\n');
        }
    }

    private static string String(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
