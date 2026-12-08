namespace AiAgent.Core;

/// <summary>Snapshot of the agent configuration handed to capabilities for one cycle.</summary>
public sealed class AgentContext(
    AgentDefinition agent,
    IReadOnlyCollection<string> projectKeys,
    IAgentClaimLock claimLock,
    IAgentErrorSink? errorSink = null,
    CapabilityRules? rules = null)
{
    public AgentDefinition Agent { get; } = agent;
    public long AgentId => Agent.Id;
    public IReadOnlyCollection<string> ProjectKeys { get; } = projectKeys;
    public IAgentClaimLock ClaimLock { get; } = claimLock;

    /// <summary>Prompt rules from the database, loaded at the start of the cycle.</summary>
    public CapabilityRules Rules { get; } = rules ?? CapabilityRules.Empty;

    /// <summary>
    /// The one place capabilities report a failure for the dashboard error icon. Never throws and does nothing
    /// without a sink. The message is cleaned before it is stored.
    /// </summary>
    public void ReportError(AgentCapabilityKind capability, string? issueKey, string? message)
    {
        try
        {
            errorSink?.Report(capability, issueKey, message);
        }
        catch
        {
            // Error reporting must never break the work.
        }
    }

    /// <summary>System prompt composed from the agent's role and behavior.</summary>
    public string SystemPrompt => PromptComposer.Compose(Agent);
}
