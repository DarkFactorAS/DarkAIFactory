using DFCommonLib.Logger;

namespace AiAgent.Core;

/// <summary>
/// Runs one <see cref="AgentLoop"/> per enabled agent. Every cycle the agent rows are reloaded: loops start
/// for new or re-enabled agents and stop for disabled or deleted ones. A run in progress finishes first.
/// With an <see cref="IAgentOwnershipLock"/>, several aiagent containers share the agents: a container starts a
/// loop only for an agent whose lock it holds, and for at most <c>maxAgents</c> agents at a time.
/// Each loop polls at its agent's own <c>poll_interval_seconds</c> (clamped to 5-86400); <c>interval</c> is only
/// the host's scan interval for noticing new, enabled, changed or deleted agents.
/// </summary>
public sealed class AgentHost(
    IAgentRepository repository,
    IEnumerable<IAgentCapability> capabilities,
    IAgentClaimLock claimLock,
    TimeSpan interval,
    IAgentStatusWriter? statusWriter = null,
    TimeSpan? heartbeatInterval = null,
    IAgentOwnershipLock? ownership = null,
    int maxAgents = int.MaxValue,
    ICapabilityRuleRepository? rules = null,
    IShutdownRepository? shutdown = null,
    string? instanceName = null,
    TimeSpan? shutdownGrace = null)
{
    /// <summary>
    /// Environment variable naming this container in <c>agent_instances</c>. Several orchestrator containers can
    /// run on one host, so each one must get its own stable name (for example its container name) instead of
    /// sharing the host name.
    /// </summary>
    public const string InstanceNameVariable = "AIAGENT_INSTANCE_NAME";

    private readonly string _instance = ResolveInstanceName(instanceName);
    private readonly TimeSpan _grace = shutdownGrace ?? TimeSpan.FromMinutes(10);
    private CancellationTokenSource? _work;
    private IDisposable? _workRegistration;
    private readonly List<(IDisposable[] Items, List<Task> Tasks)> _retired = [];
    private DateTime? _startedAt;
    private volatile bool _paused;

    private readonly IReadOnlyList<IAgentCapability> _capabilities = capabilities.ToList();
    private readonly Dictionary<long, (AgentLoop Loop, Task Task)> _loops = [];
    private readonly Dictionary<long, IDisposable> _leases = [];
    private readonly HashSet<long> _disabledWritten = [];
    private readonly Dictionary<long, string> _names = [];

    /// <summary>
    /// The explicit name, else <see cref="InstanceNameVariable"/>, else the machine name (in Docker the container
    /// hostname, which defaults to the unique container id).
    /// </summary>
    internal static string ResolveInstanceName(string? instanceName)
    {
        if (!string.IsNullOrWhiteSpace(instanceName))
        {
            return instanceName.Trim();
        }

        var configured = Environment.GetEnvironmentVariable(InstanceNameVariable);
        return string.IsNullOrWhiteSpace(configured) ? Environment.MachineName : configured.Trim();
    }

    /// <summary>Logs a line about one agent, prefixed with its name (or "agent {id}" when unknown).</summary>
    private void LogAgent(DFLogLevel level, long agentId, string message) =>
        DFLogger.LogOutput(level, "AgentHost", AgentLog.Format(
            _names.TryGetValue(agentId, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"agent {agentId}",
            message));

    /// <summary>True while a pause is active: no new work is picked up, but the process keeps running.</summary>
    public bool Paused => _paused;

    /// <summary>Creates the work token source (linked to the outer token) that the grace timer may cancel.</summary>
    private CancellationTokenSource NewWork(CancellationToken outer)
    {
        var work = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var registration = work.Token.Register(() =>
        {
            if (_paused && !outer.IsCancellationRequested)
            {
                DFLogger.LogOutput(DFLogLevel.WARNING, "AgentHost",
                    "Pause grace period expired; cancelling running work.");
            }
        });
        _workRegistration = registration;
        return work;
    }

    /// <summary>
    /// Retires the current work source: it is disposed as soon as the loops that were started with its token
    /// have completed, so pause/resume cycles do not accumulate token sources.
    /// </summary>
    private void RetireWork()
    {
        if (_work is null || _workRegistration is null)
        {
            return;
        }

        var tasks = _loops.Values.Select(entry => entry.Task).Where(task => !task.IsCompleted).ToList();
        _retired.Add((new[] { _workRegistration, _work }, tasks));
        _work = null;
        _workRegistration = null;
        DisposeFinishedRetired();
    }

    /// <summary>Disposes retired work sources whose loops have all completed.</summary>
    private void DisposeFinishedRetired()
    {
        for (var i = _retired.Count - 1; i >= 0; i--)
        {
            var (items, tasks) = _retired[i];
            if (!tasks.All(task => task.IsCompleted))
            {
                continue;
            }

            foreach (var item in items)
            {
                item.Dispose();
            }

            _retired.RemoveAt(i);
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _work = NewWork(cancellationToken);
        TryRegister();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Check for a pause first, so a pause recorded between cycles is seen before the scan
                // and no new loop is started (Reconcile starts nothing while paused).
                CheckShutdown(cancellationToken);
                DisposeFinishedRetired();
                try
                {
                    Reconcile(_work.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    DFLogger.LogOutput(DFLogLevel.ERROR, "AgentHost", $"Scanning agents failed: {exception.Message}");
                }

                await Task.Delay(interval, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }

        await Task.WhenAll(_loops.Values.Select(entry => entry.Task));
        RetireWork();
        DisposeFinishedRetired();
        _retired.Clear();
        foreach (var agentId in _leases.Keys.ToList())
        {
            ReleaseOwnership(agentId);
        }

        if (shutdown is not null && _startedAt is not null)
        {
            try
            {
                shutdown.Heartbeat(_instance, "Stopped");
            }
            catch (Exception exception)
            {
                DFLogger.LogOutput(DFLogLevel.ERROR, "AgentHost", $"Writing Stopped heartbeat failed: {exception.Message}");
            }
        }
    }

    /// <summary>Registers this instance; on failure it is retried on the next cycle.</summary>
    private void TryRegister()
    {
        if (shutdown is null || _startedAt is not null)
        {
            return;
        }

        try
        {
            var startedAt = shutdown.RegisterInstance(_instance);
            shutdown.MarkRestartedIfPending(startedAt);
            _startedAt = startedAt;
        }
        catch (Exception exception)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "AgentHost", $"Registering instance '{_instance}' failed: {exception.Message}");
        }
    }

    /// <summary>Checks the pause, then heartbeats. Database errors are logged, never thrown.</summary>
    private void CheckShutdown(CancellationToken cancellationToken)
    {
        if (shutdown is null)
        {
            return;
        }

        TryRegister();
        if (_startedAt is not { } startedAt)
        {
            return;
        }

        try
        {
            ApplyPause(shutdown.IsPaused(), cancellationToken);
        }
        catch (Exception exception)
        {
            // Keep the previous pause state.
            DFLogger.LogOutput(DFLogLevel.ERROR, "AgentHost", $"Pause check failed: {exception.Message}");
        }

        try
        {
            var state = !_paused ? "Running"
                : _loops.Values.Any(entry => !entry.Task.IsCompleted) ? "ShuttingDown" : "Paused";
            shutdown.Heartbeat(_instance, state);
            if (!_paused)
            {
                // Retried every cycle: a request older than this instance may only be consumed once every instance
                // that started before it has stopped, which can happen after this instance registered.
                shutdown.MarkRestartedIfPending(startedAt);
            }
        }
        catch (Exception exception)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "AgentHost", $"Heartbeat failed: {exception.Message}");
        }
    }

    private void ApplyPause(bool pauseActive, CancellationToken cancellationToken)
    {
        if (pauseActive && !_paused)
        {
            _paused = true;
            DFLogger.LogOutput(DFLogLevel.INFO, "AgentHost", "Pause requested; no new work is picked up.");
            foreach (var entry in _loops.Values)
            {
                entry.Loop.Stop();
            }

            _work?.CancelAfter(_grace);
        }
        else if (!pauseActive && _paused)
        {
            _paused = false;
            DFLogger.LogOutput(DFLogLevel.INFO, "AgentHost", "Pause ended; resuming work.");
            // Stop the old grace timer; loops still finishing keep their old token, which is disposed once they end.
            _work?.CancelAfter(Timeout.InfiniteTimeSpan);
            RetireWork();
            _work = NewWork(cancellationToken);
        }
    }

    internal AgentLoop LoopFor(long agentId) => _loops[agentId].Loop;

    /// <summary>Starts loops for enabled agents and stops loops of disabled or deleted agents.</summary>
    internal IReadOnlyCollection<long> Reconcile(CancellationToken cancellationToken)
    {
        foreach (var finished in _loops.Where(pair => pair.Value.Task.IsCompleted).Select(pair => pair.Key).ToList())
        {
            _loops.Remove(finished);
            ReleaseOwnership(finished);
        }

        var agents = repository.GetAllAgents();
        foreach (var agent in agents)
        {
            _names[agent.Id] = agent.Name;
        }

        var runnable = agents.Where(agent => agent.Enabled && !agent.Deleted).Select(agent => agent.Id).ToHashSet();
        foreach (var (id, entry) in _loops)
        {
            if (!runnable.Contains(id) && !entry.Loop.StopRequested)
            {
                entry.Loop.Stop();
            }
        }

        // Inactive agents without a loop (for example disabled before the host started) are marked Disabled once,
        // so a status persisted by a previous process does not linger. Agents whose loop is still finishing a run
        // keep their status; the loop writes Disabled itself when it ends.
        foreach (var agent in agents.Where(agent => !runnable.Contains(agent.Id) && !_loops.ContainsKey(agent.Id)))
        {
            if (!_disabledWritten.Contains(agent.Id) && TryWriteDisabled(agent.Id))
            {
                _disabledWritten.Add(agent.Id);
            }
        }

        foreach (var agent in agents.Where(agent => runnable.Contains(agent.Id)))
        {
            // A loop that is stopping but still finishing a run is replaced once it has ended.
            if (_loops.TryGetValue(agent.Id, out var existing))
            {
                // A changed interval is picked up by the running loop from its next wait; it is not restarted.
                existing.Loop.Interval = agent.PollInterval;
                continue;
            }

            // Another container owns the agent, or this one already runs its share. While paused, nothing starts.
            if (_paused || _loops.Count >= maxAgents || !TryTakeOwnership(agent.Id))
            {
                continue;
            }

            _disabledWritten.Remove(agent.Id);
            var loop = new AgentLoop(
                agent.Id, repository, _capabilities, claimLock, agent.PollInterval, statusWriter, heartbeatInterval, rules);
            _loops[agent.Id] = (loop, Task.Run(() => loop.RunAsync(cancellationToken), CancellationToken.None));
        }

        return _loops.Where(pair => !pair.Value.Loop.StopRequested).Select(pair => pair.Key).ToList();
    }

    /// <summary>True when this process may run the agent: no ownership lock is configured, or the lock was won.</summary>
    private bool TryTakeOwnership(long agentId)
    {
        if (ownership is null)
        {
            return true;
        }

        try
        {
            var lease = ownership.TryAcquire(agentId);
            if (lease is null)
            {
                return false;
            }

            _leases[agentId] = lease;
            LogAgent(DFLogLevel.INFO, agentId, $"This instance now runs agent {agentId}.");
            return true;
        }
        catch (Exception exception)
        {
            LogAgent(DFLogLevel.WARNING, agentId, $"Taking ownership of agent {agentId} failed: {exception.Message}");
            return false;
        }
    }

    private void ReleaseOwnership(long agentId)
    {
        if (_leases.Remove(agentId, out var lease))
        {
            lease.Dispose();
            LogAgent(DFLogLevel.INFO, agentId, $"This instance released agent {agentId}.");
        }
    }

    private bool TryWriteDisabled(long agentId)
    {
        if (statusWriter is null)
        {
            return true;
        }

        try
        {
            statusWriter.Set(agentId, AgentState.Disabled, null, null);
            return true;
        }
        catch (Exception exception)
        {
            LogAgent(DFLogLevel.WARNING, agentId, $"Writing Disabled status for agent {agentId} failed: {exception.Message}");
            return false;
        }
    }
}
