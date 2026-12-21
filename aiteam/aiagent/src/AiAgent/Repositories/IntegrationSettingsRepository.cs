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

    /// <summary>Reads the global review switch; a missing row means enabled.</summary>
    public bool LoadReviewEnabled()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `value` FROM `settings` WHERE `client` = 'shared' AND `name` = 'GitHub.ReviewEnabled'");
        using var reader = command.ExecuteReader();
        return !reader.Read() || ParseReviewEnabled(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
    }

    /// <summary>False only for "false" (case-insensitive, trimmed); everything else counts as enabled.</summary>
    internal static bool ParseReviewEnabled(string value) =>
        !string.Equals((value ?? string.Empty).Trim(), "false", StringComparison.OrdinalIgnoreCase);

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
                ReviewEnabled = ParseReviewEnabled(ReadOptional("GitHub.ReviewEnabled", "true"))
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
