using DFCommonLib.DataAccess;

namespace AiTeam.Configuration;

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

        string ReadClientOptional(string name) =>
            values.TryGetValue((client, name), out var value) ? value : string.Empty;

        string ReadSharedOptional(string name) =>
            values.TryGetValue(("shared", name), out var value) ? value.Trim() : string.Empty;

        return new IntegrationSettings
        {
            PollIntervalSeconds = pollIntervalSeconds,
            // Optional: without these rows (or with empty values) Jira is not shown.
            Jira = new JiraConnectionSettings
            {
                BaseUrl = ReadSharedOptional("Jira.JiraBaseUrl"),
                Email = ReadSharedOptional("Jira.JiraEmail"),
                ApiToken = ReadSharedOptional("Jira.JiraApiToken")
            },
            GitHub = new GitHubSettings
            {
                AgentGitHubToken = Read("shared", "GitHub.AgentGitHubToken"),
                // The dashboard performs no GitHub operations, so these per-client rows are optional.
                GitHubRepositoryToken = ReadClientOptional("GitHub.GitHubRepositoryToken"),
                AgentModel = ReadClientOptional("GitHub.AgentModel"),
                CopilotReviewTimeoutMinutes = ParseCopilotReviewTimeoutMinutes(ReadSharedOptional("GitHub.CopilotReviewTimeoutMinutes"))
            },
            Dashboard = new DashboardSettings
            {
                AiLabels = ParseAiLabels(ReadClientOptional("Dashboard.AiLabels")),
                ActiveStatuses = ParseStatuses(ReadClientOptional("Dashboard.ActiveStatuses")),
                StatusOrder = ParseStatuses(ReadClientOptional("Dashboard.StatusOrder")),
                CardLabels = ParseAiLabels(ReadClientOptional("Dashboard.CardLabels")),
                TeamName = ReadClientOptional("Dashboard.TeamName").Trim(),
                WaitingAlertMinutes = ParseWaitingAlertMinutes(ReadClientOptional("Dashboard.WaitingAlertMinutes")),
                StuckTaskMinutes = ParseStuckTaskMinutes(ReadClientOptional("Dashboard.StuckTaskMinutes")),
                SpeechLanguage = ParseSpeechLanguage(ReadClientOptional("Dashboard.SpeechLanguage"))
            },
            Claude = new ClaudeSettings
            {
                AnthropicApiKey = ReadClientOptional("Claude.AnthropicApiKey"),
                AgentModel = ReadClientOptional("Claude.AgentModel")
            }
        };
    }

    // Shared by the startup loader and the dashboard editor: split, trim, drop empties and duplicates.
    public static IReadOnlyList<string> ParseAiLabels(string value) =>
        NormalizeAiLabels(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static IReadOnlyList<string> NormalizeAiLabels(IEnumerable<string> labels) =>
        labels.Select(label => label.Trim())
            .Where(label => label.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    // Status names may contain spaces ("In Progress"): split on commas only, compare case-insensitively.
    public static IReadOnlyList<string> ParseStatuses(string value) =>
        NormalizeStatuses(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static IReadOnlyList<string> NormalizeStatuses(IEnumerable<string> statuses) =>
        statuses.Select(status => status.Trim())
            .Where(status => status.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // Absent, non-numeric or < 1 values fall back to the default of 60 minutes.
    public static int ParseWaitingAlertMinutes(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes >= 1
            ? minutes
            : DashboardSettings.DefaultWaitingAlertMinutes;

    // Absent, non-numeric or < 1 values fall back to the default of 10 minutes.
    public static int ParseStuckTaskMinutes(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes >= 1
            ? minutes
            : DashboardSettings.DefaultStuckTaskMinutes;

    // Absent, non-numeric or negative values fall back to the default of 15 minutes; 0 means the timeout is off.
    public static int ParseCopilotReviewTimeoutMinutes(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes >= 0
            ? minutes
            : GitHubSettings.DefaultCopilotReviewTimeoutMinutes;

    // Trims and matches case-insensitively; returns the canonical spelling, or the default when empty/unknown.
    public static string ParseSpeechLanguage(string? value) =>
        FindSpeechLanguage(value) ?? DashboardSettings.DefaultSpeechLanguage;

    private static string? FindSpeechLanguage(string? value) =>
        DashboardSettings.SupportedSpeechLanguages.FirstOrDefault(l =>
            string.Equals(l, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    // Writes only settings[aidashboard, Dashboard.AiLabels]; no generic settings write is exposed.
    public void SaveDashboardAiLabels(IReadOnlyList<string> labels) =>
        SaveDashboardSetting("Dashboard.AiLabels", string.Join(",", NormalizeAiLabels(labels)));

    // Writes only settings[aidashboard, Dashboard.ActiveStatuses].
    public void SaveDashboardActiveStatuses(IReadOnlyList<string> statuses) =>
        SaveDashboardSetting("Dashboard.ActiveStatuses", string.Join(",", NormalizeStatuses(statuses)));

    // Writes only settings[aidashboard, Dashboard.StatusOrder].
    public void SaveDashboardStatusOrder(IReadOnlyList<string> statuses) =>
        SaveDashboardSetting("Dashboard.StatusOrder", string.Join(",", NormalizeStatuses(statuses)));

    // Writes only settings[aidashboard, Dashboard.CardLabels].
    public void SaveDashboardCardLabels(IReadOnlyList<string> labels) =>
        SaveDashboardSetting("Dashboard.CardLabels", string.Join(",", NormalizeAiLabels(labels)));

    // Writes only settings[aidashboard, Dashboard.TeamName].
    public void SaveDashboardTeamName(string teamName) =>
        SaveDashboardSetting("Dashboard.TeamName", teamName.Trim());

    // Writes only settings[aidashboard, Dashboard.WaitingAlertMinutes]; rejects values below 1.
    public void SaveDashboardWaitingAlertMinutes(int minutes)
    {
        if (minutes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), "waitingAlertMinutes must be at least 1.");
        }

        SaveDashboardSetting("Dashboard.WaitingAlertMinutes",
            minutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Writes only settings[aidashboard, Dashboard.StuckTaskMinutes]; rejects values below 1.
    public void SaveDashboardStuckTaskMinutes(int minutes)
    {
        if (minutes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), "stuckTaskMinutes must be at least 1.");
        }

        SaveDashboardSetting("Dashboard.StuckTaskMinutes",
            minutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Writes only settings[shared, GitHub.CopilotReviewTimeoutMinutes]; rejects negative values.
    public void SaveCopilotReviewTimeoutMinutes(int minutes)
    {
        if (minutes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), "copilotReviewTimeoutMinutes must be 0 or more.");
        }

        SaveSetting("shared", "GitHub.CopilotReviewTimeoutMinutes",
            minutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // Writes only settings[aidashboard, Dashboard.SpeechLanguage]; rejects unsupported codes.
    public void SaveDashboardSpeechLanguage(string language)
    {
        var canonical = FindSpeechLanguage(language)
            ?? throw new ArgumentException("Unsupported speech language.", nameof(language));
        SaveDashboardSetting("Dashboard.SpeechLanguage", canonical);
    }

    private void SaveDashboardSetting(string name, string value) => SaveSetting("aidashboard", name, value);

    // The client is one of two hard-coded literals (never user input), so it is written into the SQL text.
    private void SaveSetting(string client, string name, string value)
    {
        var (updateSql, insertSql) = client switch
        {
            "aidashboard" => (
                "UPDATE `settings` SET `value` = @value WHERE `client` = 'aidashboard' AND `name` = @name",
                "INSERT INTO `settings` (`client`, `name`, `value`) VALUES ('aidashboard', @name, @value)"),
            "shared" => (
                "UPDATE `settings` SET `value` = @value WHERE `client` = 'shared' AND `name` = @name",
                "INSERT INTO `settings` (`client`, `name`, `value`) VALUES ('shared', @name, @value)"),
            _ => throw new ArgumentException("Unknown settings client.", nameof(client))
        };

        using (var update = connectionFactory.CreateCommand(updateSql))
        {
            update.AddParameter("@value", value);
            update.AddParameter("@name", name);
            if (update.ExecuteNonQuery() > 0)
            {
                return;
            }
        }

        using var insert = connectionFactory.CreateCommand(insertSql);
        insert.AddParameter("@name", name);
        insert.AddParameter("@value", value);
        insert.ExecuteNonQuery();
    }

    private static void ValidateClient(string client)
    {
        if (client is not ("aiagent" or "aidashboard"))
        {
            throw new ArgumentException("Unknown settings client.", nameof(client));
        }
    }
}
