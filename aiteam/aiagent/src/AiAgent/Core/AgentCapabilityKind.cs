namespace AiAgent.Core;

/// <summary>
/// Capabilities of an agent, declared in execution order: the ScrumMaster moves tasks between flow steps first,
/// then Planning, Builder and Review work on them, Merge carries out requested merges, and the optional Jira mirror copies the result to Jira last.
/// The database stores the names, so the order can change without a migration.
/// </summary>
public enum AgentCapabilityKind
{
    ScrumMaster = 0,
    Planning = 1,
    Builder = 2,
    Review = 3,
    Merge = 4,
    Jira = 5
}
