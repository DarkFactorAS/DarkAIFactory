namespace AiAgent.Core;

/// <summary>
/// Graceful shutdown coordination through the database. Only the database clock is used, so containers with
/// different clocks agree on which request is newer than which instance start.
/// </summary>
public interface IShutdownRepository
{
    /// <summary>Registers (or re-registers) this instance as Running and returns its database start time.</summary>
    DateTime RegisterInstance(string instance);

    /// <summary>Marks the latest shutdown request as restarted when it is older than this instance's start.</summary>
    void MarkRestartedIfPending(DateTime startedAt);

    /// <summary>Writes the instance heartbeat and its state (Running, ShuttingDown, Stopped).</summary>
    void Heartbeat(string instance, string state);

    /// <summary>True when the latest shutdown request is still pending and newer than <paramref name="startedAt"/>.</summary>
    bool IsShutdownRequested(DateTime startedAt);
}
