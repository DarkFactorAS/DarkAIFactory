using AiAgent.Core;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AiAgent.Capabilities.Jira;

/// <summary>
/// The Jira mirror writes task state to Jira and reads existing labels once when migrating a Jira-backed task into the
/// local task tracker. Jira is never read to discover work.
/// </summary>
public interface IJiraMirrorClient
{
    /// <summary>Creates a Jira issue (a sub-task when <paramref name="parentJiraKey"/> is set) and returns its key.</summary>
    Task<string> CreateIssueAsync(
        string projectKey, string title, string description, IReadOnlyCollection<string> labels, string? parentJiraKey,
        CancellationToken cancellationToken);

    /// <summary>Overwrites summary, description and labels.</summary>
    Task UpdateIssueAsync(
        string issueKey, string title, string description, IReadOnlyCollection<string> labels, CancellationToken cancellationToken);

    /// <summary>Reads the current labels of an existing Jira issue before its local task is enabled for processing.</summary>
    Task<IReadOnlyList<string>> GetLabelsAsync(string issueKey, CancellationToken cancellationToken);

    Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken);
    Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken);
}

public sealed class JiraClient : IJiraMirrorClient, IDisposable
{
    private readonly JiraCapabilityConfig _configuration;
    private readonly HttpClient _httpClient;

    public JiraClient(JiraCapabilityConfig configuration, HttpMessageHandler? handler = null)
    {
        _configuration = configuration;
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.BaseAddress = configuration.BaseUrl;
        var credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{configuration.Email}:{configuration.ApiToken}"));
        LogRedactor.RegisterSecret(configuration.ApiToken);
        LogRedactor.RegisterSecret(credentials);
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiAgent/1.0");
    }

    public async Task<string> CreateIssueAsync(
        string projectKey, string title, string description, IReadOnlyCollection<string> labels, string? parentJiraKey,
        CancellationToken cancellationToken)
    {
        var fields = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = projectKey },
            ["issuetype"] = new JsonObject
            {
                ["name"] = parentJiraKey is null ? _configuration.TaskIssueType : _configuration.SubtaskIssueType
            },
            ["summary"] = SanitizeSummary(title),
            ["description"] = CreateAdfDocument(TruncateDescription(description)),
            ["labels"] = new JsonArray(SanitizeLabels(labels).Select(label => (JsonNode)JsonValue.Create(label)!).ToArray())
        };
        if (parentJiraKey is not null)
        {
            fields["parent"] = new JsonObject { ["key"] = parentJiraKey };
        }

        using var response = await _httpClient.PostAsJsonAsync(
            "/rest/api/3/issue", new JsonObject { ["fields"] = fields }, cancellationToken);
        await EnsureSuccessAsync(response, "create", projectKey, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.TryGetProperty("key", out var key) &&
            key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } value
            ? value
            : throw new InvalidDataException("Jira did not return a key for the created issue.");
    }

    public async Task UpdateIssueAsync(
        string issueKey, string title, string description, IReadOnlyCollection<string> labels,
        CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["fields"] = new JsonObject
            {
                ["summary"] = SanitizeSummary(title),
                ["description"] = CreateAdfDocument(TruncateDescription(description)),
                ["labels"] = new JsonArray(SanitizeLabels(labels).Select(label => (JsonNode)JsonValue.Create(label)!).ToArray())
            }
        };
        using var response = await _httpClient.PutAsJsonAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", body, cancellationToken);
        await EnsureSuccessAsync(response, "update", issueKey, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetLabelsAsync(string issueKey, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}?fields=labels", cancellationToken);
        await EnsureSuccessAsync(response, "getLabels", issueKey, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("fields", out var fields) ||
            fields.ValueKind != JsonValueKind.Object ||
            !fields.TryGetProperty("labels", out var labels) ||
            labels.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Jira issue {issueKey} did not return a labels array.");
        }

        var result = new List<string>();
        foreach (var label in labels.EnumerateArray())
        {
            if (label.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(label.GetString()))
            {
                throw new InvalidDataException($"Jira issue {issueKey} returned an invalid label.");
            }

            result.Add(label.GetString()!.Trim());
        }

        return result.Distinct(StringComparer.Ordinal).ToList();
    }

    public async Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["body"] = CreateAdfDocument(text)
        };
        using var response = await _httpClient.PostAsJsonAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/comment",
            body,
            cancellationToken);
        await EnsureSuccessAsync(response, "comment", issueKey, cancellationToken);
    }

    public async Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken)
    {
        var path = $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/transitions";
        string? destinationTransitionId = null;
        string? nameTransitionId = null;
        var available = new List<string>();
        using (var response = await _httpClient.GetAsync(path, cancellationToken))
        {
            await EnsureSuccessAsync(response, "transition", issueKey, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.TryGetProperty("transitions", out var transitions))
            {
                foreach (var transition in transitions.EnumerateArray())
                {
                    var name = ReadString(transition, "name");
                    var target = transition.TryGetProperty("to", out var to) ? ReadString(to, "name") : string.Empty;
                    available.Add(target.Length > 0 ? target : name);
                    if (string.IsNullOrEmpty(destinationTransitionId) &&
                        string.Equals(target, statusName, StringComparison.OrdinalIgnoreCase))
                    {
                        destinationTransitionId = ReadString(transition, "id");
                    }

                    if (string.IsNullOrEmpty(nameTransitionId) &&
                        string.Equals(name, statusName, StringComparison.OrdinalIgnoreCase))
                    {
                        nameTransitionId = ReadString(transition, "id");
                    }
                }
            }
        }

        var transitionId = destinationTransitionId ?? nameTransitionId;
        if (string.IsNullOrEmpty(transitionId))
        {
            var current = await GetStatusAsync(issueKey, cancellationToken);
            if (string.Equals(current, statusName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Jira issue {issueKey} has no transition to \"{statusName}\". " +
                $"Available transitions: {(available.Count == 0 ? "none" : string.Join(", ", available))}.");
        }

        var body = new { transition = new { id = transitionId } };
        using var transitionResponse = await _httpClient.PostAsJsonAsync(path, body, cancellationToken);
        await EnsureSuccessAsync(transitionResponse, "transition", issueKey, cancellationToken);
    }

    public void Dispose() => _httpClient.Dispose();

    private async Task<string> GetStatusAsync(string issueKey, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}?fields=status", cancellationToken);
        await EnsureSuccessAsync(response, "getStatus", issueKey, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return document.RootElement.TryGetProperty("fields", out var fields) &&
            fields.TryGetProperty("status", out var status)
            ? ReadString(status, "name")
            : string.Empty;
    }

    private const int MaxDetailsLength = 1024;

    /// <summary>
    /// Returns when the response succeeded; otherwise throws a <see cref="JiraRequestException"/> whose message contains
    /// Jira's own explanation (<c>errorMessages</c> and <c>errors</c>, or the raw body), redacted and cut to 1024 characters.
    /// </summary>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response, string operation, string key, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            body = string.Empty;
        }

        // Redact first so a secret straddling the length limit is replaced in full before truncation.
        var details = LogRedactor.Redact(ExtractJiraMessages(body) ?? CollapseWhitespace(body));
        if (details.Length > MaxDetailsLength)
        {
            details = details[..MaxDetailsLength] + "…";
        }

        throw new JiraRequestException(operation, key, response.StatusCode, details);
    }

    private static string? ExtractJiraMessages(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var parts = new List<string>();
            if (root.TryGetProperty("errorMessages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            {
                parts.AddRange(messages.EnumerateArray()
                    .Where(message => message.ValueKind == JsonValueKind.String)
                    .Select(message => message.GetString()!));
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                parts.AddRange(errors.EnumerateObject()
                    .Where(error => error.Value.ValueKind == JsonValueKind.String)
                    .Select(error => $"{error.Name}: {error.Value.GetString()}"));
            }

            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string ReadString(JsonElement parent, string propertyName) =>
        parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private const int MaxSummaryLength = 255;
    private const int MaxLabelLength = 255;
    private const int MaxDescriptionLength = 32000;
    private const string TruncationMarker = "\n\n…(truncated)";

    internal static IReadOnlyList<string> SanitizeLabels(IEnumerable<string> labels)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var label in labels)
        {
            var cleaned = Regex.Replace((label ?? string.Empty).Trim(), @"\s+", "-");
            if (cleaned.Length > MaxLabelLength)
            {
                cleaned = cleaned[..MaxLabelLength];
            }

            if (cleaned.Length > 0 && seen.Add(cleaned))
            {
                result.Add(cleaned);
            }
        }

        return result;
    }

    internal static string SanitizeSummary(string title)
    {
        var cleaned = title.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        return cleaned.Length > MaxSummaryLength ? cleaned[..MaxSummaryLength] : cleaned;
    }

    internal static string TruncateDescription(string description) =>
        description.Length <= MaxDescriptionLength
            ? description
            : description[..(MaxDescriptionLength - TruncationMarker.Length)] + TruncationMarker;

    internal static JsonObject CreateAdfDocument(string text)
    {
        var paragraphs = new JsonArray();
        foreach (var paragraphText in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n"))
        {
            var content = new JsonArray();
            var lines = paragraphText.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (index > 0)
                {
                    content.Add(new JsonObject { ["type"] = "hardBreak" });
                }

                if (lines[index].Length > 0)
                {
                    content.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = lines[index]
                    });
                }
            }

            paragraphs.Add(new JsonObject
            {
                ["type"] = "paragraph",
                ["content"] = content
            });
        }

        return new JsonObject
        {
            ["type"] = "doc",
            ["version"] = 1,
            ["content"] = paragraphs
        };
    }
}
