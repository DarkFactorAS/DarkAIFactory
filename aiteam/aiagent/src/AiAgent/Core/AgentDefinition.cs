namespace AiAgent.Core;

public sealed record AgentDefinition(
    long Id,
    string Name,
    string Role,
    string Behavior,
    string LlmProvider,
    string? LlmModel,
    bool Enabled,
    bool Deleted,
    int PollIntervalSeconds = AgentDefinition.DefaultPollIntervalSeconds,
    string? LlmModelStatus = null)
{
    public const string StatusActive = "active";
    public const string StatusPaused = "paused";
    public const string StatusInactive = "inactive";

    public bool ModelPaused => string.Equals(LlmModelStatus?.Trim(), StatusPaused, StringComparison.OrdinalIgnoreCase);

    public bool ModelInactive => string.Equals(LlmModelStatus?.Trim(), StatusInactive, StringComparison.OrdinalIgnoreCase);

    public const int DefaultPollIntervalSeconds = 30;
    public const int MinPollIntervalSeconds = 5;
    public const int MaxPollIntervalSeconds = 86400;

    /// <summary>The agent's poll interval, clamped to 5-86400 seconds.</summary>
    public TimeSpan PollInterval =>
        TimeSpan.FromSeconds(Math.Clamp(PollIntervalSeconds, MinPollIntervalSeconds, MaxPollIntervalSeconds));
}

public sealed record AgentPullRequestRecord(
    long AgentId, string JiraKey, string RepositoryUrl, long PullRequestNumber, string PullRequestUrl);
