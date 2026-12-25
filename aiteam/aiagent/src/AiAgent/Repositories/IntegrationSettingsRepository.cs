using DFCommonLib.DataAccess;

using AiAgent.Core;
namespace AiAgent.Repositories;

public sealed class IntegrationSettingsRepository(IDbConnectionFactory connectionFactory)
{
    public IntegrationSettings Load(string client, int pollIntervalSeconds = 30)
    {
        ValidateClient(client);
        using var command = connectionFactory.CreateCommand(
            "SELECT `client`, `name`, `value` FROM `settings` WHERE `client` = 'shared' OR `client` = @client");
        command.AddParameter("@client", client);
        using var reader = command.ExecuteReader();
        var values = new Dictionary<(string Client, string Name), string>();
        while (reader.Read())
        {
            values.Add((reader.GetString(0), reader.GetString(1)), reader.GetString(2));
        }

        return FromValues(client, values, pollIntervalSeconds);
    }

    internal static IntegrationSettings FromValues(
        string client, IReadOnlyDictionary<(string Client, string Name), string> values,
        int pollIntervalSeconds = 30)
    {
        ValidateClient(client);
        string Read(string scope, string name) =>
            values.TryGetValue((scope, name), out var value)
                ? value
                : throw new InvalidOperationException($"Required database setting settings[{scope}, {name}] is missing.");

        var defaults = new JiraSettings();
        string ReadOptional(string name, string defaultValue) =>
            values.TryGetValue(("shared", name), out var value) ? value : defaultValue;

        string ReadClientOptional(string name) =>
            values.TryGetValue((client, name), out var value) ? value : string.Empty;

        var settings = new IntegrationSettings
        {
            PollIntervalSeconds = pollIntervalSeconds,
            Jira = new JiraSettings
            {
                // Jira is optional: without these rows (or with empty values) the Jira mirror stays off.
                JiraBaseUrl = ReadOptional("Jira.JiraBaseUrl", string.Empty),
                JiraEmail = ReadOptional("Jira.JiraEmail", string.Empty),
                JiraApiToken = ReadOptional("Jira.JiraApiToken", string.Empty),
                JiraSubtaskIssueType = ReadOptional("Jira.JiraSubtaskIssueType", defaults.JiraSubtaskIssueType),
                JiraAutoApproveSmallChanges = ReadOptional(
                    "Jira.JiraAutoApproveSmallChanges", defaults.JiraAutoApproveSmallChanges),
                JiraTaskIssueType = ReadOptional("Jira.JiraTaskIssueType", defaults.JiraTaskIssueType)
            },
            GitHub = new GitHubSettings
            {
                AgentGitHubToken = Read("shared", "GitHub.AgentGitHubToken"),
                GitHubRepositoryToken = Read(client, "GitHub.GitHubRepositoryToken"),
                AgentModel = values.TryGetValue((client, "GitHub.AgentModel"), out var agentModel)
                    ? agentModel
                    : string.Empty,
                CopilotReviewTimeoutMinutes = ParseCopilotReviewTimeoutMinutes(ReadOptional("GitHub.CopilotReviewTimeoutMinutes", string.Empty))
            },
            Claude = new ClaudeSettings
            {
                AnthropicApiKey = ReadClientOptional("Claude.AnthropicApiKey"),
                AgentModel = ReadClientOptional("Claude.AgentModel")
            }
        };

        RegisterSecret(settings.Jira.JiraApiToken);
        RegisterSecret(settings.GitHub.AgentGitHubToken);
        RegisterSecret(settings.GitHub.GitHubRepositoryToken);
        RegisterSecret(settings.Claude.AnthropicApiKey);
        return settings;
    }

    // Absent, non-numeric or negative values fall back to the default of 15 minutes; 0 means the timeout is off.
    internal static int ParseCopilotReviewTimeoutMinutes(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes >= 0
            ? minutes
            : GitHubSettings.DefaultCopilotReviewTimeoutMinutes;

    // Consumers may trim these values before use, so register both the raw and trimmed forms.
    private static void RegisterSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            LogRedactor.RegisterSecret(secret);
            return;
        }

        LogRedactor.RegisterSecret(secret);
        var trimmed = secret.Trim();
        if (!string.Equals(trimmed, secret, StringComparison.Ordinal))
        {
            LogRedactor.RegisterSecret(trimmed);
        }
    }

    private static void ValidateClient(string client)
    {
        if (client is not ("aiagent" or "aidashboard"))
        {
            throw new ArgumentException("Unknown settings client.", nameof(client));
        }
    }
}
