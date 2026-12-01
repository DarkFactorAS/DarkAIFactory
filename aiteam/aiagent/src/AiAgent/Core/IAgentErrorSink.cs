namespace AiAgent.Core;

/// <summary>Receives failures of an agent so the dashboard can show where they came from (DFAI-268).</summary>
public interface IAgentErrorSink
{
    /// <summary>Records a failure. <paramref name="issueKey"/> is null when no issue is known.</summary>
    void Report(AgentCapabilityKind capability, string? issueKey, string? message);
}
