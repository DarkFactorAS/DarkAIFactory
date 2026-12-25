namespace AiAgent.Core;

public sealed class IntegrationSettings
{
    public JiraSettings Jira { get; set; } = new();
    public GitHubSettings GitHub { get; set; } = new();
    public ClaudeSettings Claude { get; set; } = new();
    public int PollIntervalSeconds { get; set; } = 30;
}

/// <summary>
/// Settings of the optional Jira mirror. Without base URL, email or API token Jira is not used at all. The Jira status of
/// each flow step is <c>task_flow_steps.jira_status</c>, not a setting.
/// </summary>
public sealed class JiraSettings
{
    public string JiraBaseUrl { get; set; } = string.Empty;
    public string JiraEmail { get; set; } = string.Empty;
    public string JiraApiToken { get; set; } = string.Empty;
    public string JiraSubtaskIssueType { get; set; } = "Sub-task";
    public string JiraAutoApproveSmallChanges { get; set; } = "true";
    public string JiraTaskIssueType { get; set; } = "Task";
}

public sealed class GitHubSettings
{
    public string AgentGitHubToken { get; set; } = string.Empty;
    public string GitHubRepositoryToken { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;

    public const int DefaultCopilotReviewTimeoutMinutes = 15;

    /// <summary>
    /// Minutes a sub-task PR may stay in InReview with no Copilot review activity before it is merged anyway.
    /// 0 turns the timeout off; absent, non-numeric or negative values mean the default of 15.
    /// </summary>
    public int CopilotReviewTimeoutMinutes { get; set; } = DefaultCopilotReviewTimeoutMinutes;
}

public sealed class ClaudeSettings
{
    // Anthropic API key (sk-ant-api...) or Claude Code OAuth token (sk-ant-oat...); read for the aiagent client only.
    public string AnthropicApiKey { get; set; } = string.Empty;
    public string AgentModel { get; set; } = string.Empty;
}
