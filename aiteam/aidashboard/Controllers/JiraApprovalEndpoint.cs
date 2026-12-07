using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiDashboard.Tasks;
using AiTeam.Configuration;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public interface IJiraLabelClient
{
    Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken);

    Task ClearLabelsAsync(string issueKey, CancellationToken cancellationToken);

    Task TransitionToStatusAsync(string issueKey, string statusName, CancellationToken cancellationToken);
}

// Adds one label to a Jira issue (PUT update.labels.add); no other field is changed.
public sealed class JiraLabelClient : IJiraLabelClient
{
    private readonly HttpClient _httpClient;

    public JiraLabelClient(IntegrationSettings settings, HttpClient httpClient)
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

    public static string BuildBody(string label) =>
        JsonSerializer.Serialize(new { update = new { labels = new[] { new { add = label } } } });

    public static string BuildClearBody() =>
        JsonSerializer.Serialize(new { fields = new { labels = Array.Empty<string>() } });

    public async Task ClearLabelsAsync(string issueKey, CancellationToken cancellationToken)
    {
        using var content = new StringContent(BuildClearBody(), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PutAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    // Moves the issue to statusName: prefers a transition whose target status matches, then the transition name.
    public async Task TransitionToStatusAsync(string issueKey, string statusName, CancellationToken cancellationToken)
    {
        var path = $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}/transitions";
        string json;
        using (var response = await _httpClient.GetAsync(path, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync(cancellationToken);
        }

        var transitionId = FindTransitionId(json, statusName)
            ?? throw new InvalidOperationException($"No Jira transition to '{statusName}' is available for {issueKey}.");
        using var content = new StringContent(
            JsonSerializer.Serialize(new { transition = new { id = transitionId } }), Encoding.UTF8, "application/json");
        using var post = await _httpClient.PostAsync(path, content, cancellationToken);
        post.EnsureSuccessStatusCode();
    }

    public static string? FindTransitionId(string transitionsJson, string statusName)
    {
        using var document = JsonDocument.Parse(transitionsJson);
        if (!document.RootElement.TryGetProperty("transitions", out var transitions))
        {
            return null;
        }

        string? byTarget = null;
        string? byName = null;
        foreach (var transition in transitions.EnumerateArray())
        {
            var id = ReadString(transition, "id");
            var name = ReadString(transition, "name");
            var target = transition.TryGetProperty("to", out var to) ? ReadString(to, "name") : string.Empty;
            if (byTarget is null && string.Equals(target, statusName, StringComparison.OrdinalIgnoreCase))
            {
                byTarget = id;
            }

            if (byName is null && string.Equals(name, statusName, StringComparison.OrdinalIgnoreCase))
            {
                byName = id;
            }
        }

        var result = byTarget ?? byName;
        return string.IsNullOrEmpty(result) ? null : result;
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    public async Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        using var content = new StringContent(BuildBody(label), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PutAsync(
            $"/rest/api/3/issue/{Uri.EscapeDataString(issueKey)}", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

public sealed record ApprovalLabels(
    string ApprovalLabel,
    string ApprovedLabel,
    string MergeRequestedLabel = WorkflowApprovalLabelSource.DefaultMergeRequestedLabel,
    string ReadyToMergeLabel = WorkflowApprovalLabelSource.DefaultReadyToMergeLabel,
    string FailureLabel = WorkflowApprovalLabelSource.DefaultFailureLabel,
    string NeedsCloserLookLabel = WorkflowApprovalLabelSource.DefaultNeedsCloserLookLabel);

public interface IApprovalLabelSource
{
    ApprovalLabels Get();
}

// Reads workflow_labels for the aiagent; missing keys fall back to the agent's defaults.
public sealed class WorkflowApprovalLabelSource(WorkflowLabelRepository repository) : IApprovalLabelSource
{
    public const string DefaultApprovalLabel = "aiagent-awaiting-approval";
    public const string DefaultApprovedLabel = "aiagent-approved";
    public const string DefaultMergeRequestedLabel = "aiagent-merge-requested";
    public const string DefaultReadyToMergeLabel = "aiagent-ready-to-merge";
    public const string DefaultFailureLabel = "aiagent-failed";
    public const string DefaultNeedsCloserLookLabel = "aiagent-needs-closer-look";

    public ApprovalLabels Get()
    {
        var labels = repository.Load("aiagent");
        return new ApprovalLabels(
            Pick(labels, "ApprovalLabel", DefaultApprovalLabel),
            Pick(labels, "ApprovedLabel", DefaultApprovedLabel),
            Pick(labels, "MergeRequestedLabel", DefaultMergeRequestedLabel),
            DefaultReadyToMergeLabel,
            Pick(labels, "FailureLabel", DefaultFailureLabel),
            DefaultNeedsCloserLookLabel);
    }

    private static string Pick(WorkflowLabels labels, string key, string fallback)
    {
        try
        {
            return labels.Get(key);
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }
}

public static partial class JiraApprovalEndpoint
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*-[0-9]+$")]
    private static partial Regex KeyPattern();

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/tasks/{key}/approve", HandleAsync).RequireAuthorization();

    public static IResult ConfigAsync(
        AiDashboard.Agents.IAgentDefinitionRepository repository, IApprovalLabelSource labelSource)
    {
        var keys = repository.ListProjectKeys();
        var labels = labelSource.Get();
        return Results.Ok(new
        {
            projectKey = keys.FirstOrDefault(),
            projectKeys = keys,
            approvalLabel = labels.ApprovalLabel,
            approvedLabel = labels.ApprovedLabel,
            mergeRequestedLabel = labels.MergeRequestedLabel,
            readyToMergeLabel = labels.ReadyToMergeLabel,
            failureLabel = labels.FailureLabel,
            needsCloserLookLabel = labels.NeedsCloserLookLabel
        });
    }

    public static async Task<IResult> HandleAsync(
        IJiraLabelClient client, IActiveAiTaskService activeTasks, IApprovalLabelSource labelSource,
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

            var labels = labelSource.Get();
            var taskLabels = task.Labels ?? [];
            if (!taskLabels.Contains(labels.ApprovalLabel, StringComparer.OrdinalIgnoreCase))
            {
                return Results.Conflict(new { error = "The task is not awaiting approval." });
            }

            if (!taskLabels.Contains(labels.ApprovedLabel, StringComparer.OrdinalIgnoreCase))
            {
                await client.AddLabelAsync(task.Key, labels.ApprovedLabel, cancellationToken);
            }

            return Results.Ok(new { key = task.Key, label = labels.ApprovedLabel });
        }
        catch (Exception ex) when (
            ex is HttpRequestException or InvalidOperationException or InvalidDataException or
                JsonException or KeyNotFoundException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "JiraApproval", ex.Message);
            return Results.Problem("Unable to approve the task in Jira.", statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
