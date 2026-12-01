namespace AiTeam.Configuration;

public sealed class IntegrationSettings
{
    public JiraSettings Jira { get; set; } = new();
    public GitHubSettings GitHub { get; set; } = new();
    public ClaudeSettings Claude { get; set; } = new();
    public DashboardSettings Dashboard { get; set; } = new();
    public int PollIntervalSeconds { get; set; } = 30;
}

public sealed class JiraSettings
{
    public string JiraBaseUrl { get; set; } = string.Empty;
    public string JiraEmail { get; set; } = string.Empty;
    public string JiraApiToken { get; set; } = string.Empty;
    public string JiraStatusName { get; set; } = "Selected for Development";
    public string JiraInProgressStatus { get; set; } = "In Progress";
    public string JiraInReviewStatus { get; set; } = "In Review";
    public string JiraAssigneeAccountId { get; set; } = string.Empty;
    public string JiraAnalysisOnlyStatus { get; set; } = "Code Review";
    public string JiraDoneStatus { get; set; } = "Done";
    public string JiraSubtaskIssueType { get; set; } = "Sub-task";
    public string JiraTaskIssueType { get; set; } = "Task";
    public string JiraAutoApproveSmallChanges { get; set; } = "true";
}

public sealed class GitHubSettings
{
    public string AgentGitHubToken { get; set; } = string.Empty;
    public string GitHubRepositoryToken { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;
}

public sealed class ClaudeSettings
{
    // Anthropic API key (sk-ant-api...) or Claude Code OAuth token (sk-ant-oat...); read for the aiagent client only.
    public string AnthropicApiKey { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;
}

public sealed class DashboardSettings
{
    // Jira labels that mark an issue as handled by AI. Empty means: fall back to the workflow labels.
    // Replaceable at runtime (dashboard editor); readers get an immutable snapshot per access.
    private volatile IReadOnlyList<string> _aiLabels = [];

    public IReadOnlyList<string> AiLabels
    {
        get => _aiLabels;
        set => _aiLabels = value.ToArray();
    }

    // Jira status names shown in the Top 5 AI tasks panel. Empty means: every non-Done status.
    private volatile IReadOnlyList<string> _activeStatuses = [];

    public IReadOnlyList<string> ActiveStatuses
    {
        get => _activeStatuses;
        set => _activeStatuses = value.ToArray();
    }

    // Jira labels shown as badges on the Top 5 AI task cards. Empty means: the dashboard's built-in defaults.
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
}
