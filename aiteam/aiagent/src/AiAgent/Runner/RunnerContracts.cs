namespace AiAgent.Runner;

public static class RunnerModes
{
    public const string Plan = "plan";
    public const string Implement = "implement";
    public const string Review = "review";
    public const string Merge = "merge";

    public static bool IsValid(string? mode) => mode is Plan or Implement or Review or Merge;
}

/// <summary>Body of <c>POST /run</c>.</summary>
public sealed record RunnerRequest(
    string Provider = "claude",
    string Model = "",
    string Mode = RunnerModes.Plan,
    string Workspace = "",
    string Prompt = "",
    string? CopilotToken = null);

/// <summary>
/// Token usage of one runner call. The cache, cost, tool-call and turn values are null when the provider does not
/// report them (Copilot reports none).
/// </summary>
public sealed record RunnerUsage(
    long InputTokens,
    long OutputTokens,
    long? CacheReadTokens = null,
    long? CacheWriteTokens = null,
    decimal? CostUsd = null,
    int? ToolCalls = null,
    int? NumTurns = null);

public sealed record RunnerToolCall(string Name, int Count);

/// <summary>
/// Quota utilization the provider reported during a call (Claude's <c>rate_limit_event</c>).
/// <c>Window</c> is <c>five_hour</c> or <c>weekly</c>; <c>Utilization</c> is 0-1.
/// </summary>
public sealed record RunnerRateLimit(string Window, double Utilization, DateTime? ResetsAt, DateTime MeasuredAt);

/// <summary>Response of <c>POST /run</c>.</summary>
public sealed record RunnerResponse(
    int ExitCode,
    string Output,
    RunnerUsage? Usage,
    IReadOnlyList<RunnerToolCall>? ToolCalls,
    long LlmDurationMs,
    IReadOnlyList<RunnerRateLimit>? RateLimits = null);

/// <summary>Thrown by the client when the runner has no free job slot; retry in the next cycle.</summary>
public sealed class RunnerBusyException(string message) : Exception(message);
