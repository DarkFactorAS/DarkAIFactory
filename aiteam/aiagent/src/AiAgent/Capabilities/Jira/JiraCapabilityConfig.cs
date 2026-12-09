using AiAgent.Core;

namespace AiAgent.Capabilities.Jira;

/// <summary>
/// Connection settings of the optional Jira mirror. <see cref="TryFrom"/> returns null when Jira is not configured
/// (no base URL, email or API token): the system then runs without Jira.
/// </summary>
public sealed record JiraCapabilityConfig(
    Uri BaseUrl,
    string Email,
    string ApiToken,
    string TaskIssueType = "Task",
    string SubtaskIssueType = "Sub-task")
{
    /// <summary>Most tasks written to Jira in one cycle, so a large backlog is mirrored gradually.</summary>
    public const int MaxTasksPerCycle = 25;

    public static JiraCapabilityConfig? TryFrom(IntegrationSettings settings)
    {
        var jira = settings.Jira;
        if (string.IsNullOrWhiteSpace(jira.JiraBaseUrl) ||
            string.IsNullOrWhiteSpace(jira.JiraEmail) ||
            string.IsNullOrWhiteSpace(jira.JiraApiToken))
        {
            return null;
        }

        if (!Uri.TryCreate(jira.JiraBaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException("JiraBaseUrl must be an https URL without embedded credentials.");
        }

        return new JiraCapabilityConfig(
            uri, jira.JiraEmail.Trim(), jira.JiraApiToken.Trim(),
            Get(jira.JiraTaskIssueType, "Task"),
            Get(jira.JiraSubtaskIssueType, "Sub-task"));
    }

    private static string Get(string? value, string defaultValue) =>
        string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
}
