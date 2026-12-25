namespace AiTeam.Configuration;

public sealed class IntegrationSettings
{
    public JiraConnectionSettings Jira { get; set; } = new();
    public GitHubSettings GitHub { get; set; } = new();
    public ClaudeSettings Claude { get; set; } = new();
    public DashboardSettings Dashboard { get; set; } = new();
    public int PollIntervalSeconds { get; set; } = 30;
}

/// <summary>
/// The optional Jira connection (shared settings <c>Jira.JiraBaseUrl</c>, <c>Jira.JiraEmail</c>,
/// <c>Jira.JiraApiToken</c>). Jira is used only when all three are set and the base URL is an absolute https URL
/// without embedded credentials.
/// </summary>
public sealed class JiraConnectionSettings
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string ApiToken { get; set; } = string.Empty;

    public bool IsConfigured =>
        Email.Length > 0 && ApiToken.Length > 0 &&
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);

    /// <summary>The base URL without a trailing slash, or null when Jira is not configured. Never a secret.</summary>
    public string? PublicBaseUrl => IsConfigured ? BaseUrl.TrimEnd('/') : null;
}

public sealed class GitHubSettings
{
    public string AgentGitHubToken { get; set; } = string.Empty;
    public string GitHubRepositoryToken { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;

    public const int DefaultCopilotReviewTimeoutMinutes = 15;

    private volatile int _copilotReviewTimeoutMinutes = DefaultCopilotReviewTimeoutMinutes;

    /// <summary>
    /// Minutes a sub-task PR may stay in InReview with no Copilot review activity before it is merged anyway.
    /// 0 turns the timeout off; negative values fall back to the default of 15.
    /// </summary>
    public int CopilotReviewTimeoutMinutes
    {
        get => _copilotReviewTimeoutMinutes;
        set => _copilotReviewTimeoutMinutes = value < 0 ? DefaultCopilotReviewTimeoutMinutes : value;
    }
}

public sealed class ClaudeSettings
{
    // Anthropic API key (sk-ant-api...) or Claude Code OAuth token (sk-ant-oat...); read for the aiagent client only.
    public string AnthropicApiKey { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;
}

public sealed class DashboardSettings
{
    // Flags that mark a task as handled by AI. Empty means: fall back to the workflow labels.
    // Replaceable at runtime (dashboard editor); readers get an immutable snapshot per access.
    private volatile IReadOnlyList<string> _aiLabels = [];

    public IReadOnlyList<string> AiLabels
    {
        get => _aiLabels;
        set => _aiLabels = value.ToArray();
    }

    // Jira status names shown in the AI tasks panel. Empty means: every non-Done status.
    private volatile IReadOnlyList<string> _activeStatuses = [];

    public IReadOnlyList<string> ActiveStatuses
    {
        get => _activeStatuses;
        set => _activeStatuses = value.ToArray();
    }

    // Preferred display order of Jira status names. Empty means: the dashboard's default order.
    private volatile IReadOnlyList<string> _statusOrder = [];

    public IReadOnlyList<string> StatusOrder
    {
        get => _statusOrder;
        set => _statusOrder = value.ToArray();
    }

    // Jira labels shown as badges on the AI task cards. Empty means: the dashboard's built-in defaults.
    private volatile IReadOnlyList<string> _cardLabels = [];

    public IReadOnlyList<string> CardLabels
    {
        get => _cardLabels;
        set => _cardLabels = value.ToArray();
    }

    // Team name shown in the dashboard title ("DarkAIFactory - <team name>"). Empty means: the default title.
    private volatile string _teamName = "";

    public string TeamName
    {
        get => _teamName;
        set => _teamName = value ?? "";
    }

    public const int DefaultWaitingAlertMinutes = 60;

    // Minutes a task may wait before the dashboard raises an alert. Always >= 1; defaults to 60.
    private volatile int _waitingAlertMinutes = DefaultWaitingAlertMinutes;

    public int WaitingAlertMinutes
    {
        get => _waitingAlertMinutes;
        set => _waitingAlertMinutes = value < 1 ? DefaultWaitingAlertMinutes : value;
    }

    public const int DefaultStuckTaskMinutes = 10;

    // Intended threshold (minutes) after which a running task is flagged as taking a long time.
    // Always >= 1; defaults to 10. Persisted and exposed via the settings API/UI, and consumed by the
    // StuckContext and TaskCard logic to flag long-running tasks. (The dashboard's reviewStuck path is
    // separate and uses the aiagent-review-stuck label.)
    private volatile int _stuckTaskMinutes = DefaultStuckTaskMinutes;

    public int StuckTaskMinutes
    {
        get => _stuckTaskMinutes;
        set => _stuckTaskMinutes = value < 1 ? DefaultStuckTaskMinutes : value;
    }

    public const string DefaultSpeechLanguage = "nb-NO";

    public static readonly IReadOnlyList<string> SupportedSpeechLanguages = ["nb-NO", "en-US"];

    // Team speech-recognition language. Stores the canonical spelling of a supported code
    // (case-insensitive match); null, empty or unsupported values fall back to the default.
    private volatile string _speechLanguage = DefaultSpeechLanguage;

    public string SpeechLanguage
    {
        get => _speechLanguage;
        set => _speechLanguage = IntegrationSettingsRepository.ParseSpeechLanguage(value);
    }
}
