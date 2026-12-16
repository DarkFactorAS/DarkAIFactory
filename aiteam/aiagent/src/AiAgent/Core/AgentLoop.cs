using DFCommonLib.Logger;

namespace AiAgent.Core;

/// <summary>
/// Runs one agent. Every cycle reloads the agent row, its capabilities, projects and prompt rules, so edits in the
/// database take effect on the next cycle without a restart. A disabled or deleted agent idles.
/// <see cref="Stop"/> ends the loop between cycles; a capability run in progress is allowed to finish.
/// </summary>
public sealed class AgentLoop(
    long agentId,
    IAgentRepository repository,
    IEnumerable<IAgentCapability> capabilities,
    IAgentClaimLock claimLock,
    TimeSpan interval,
    IAgentStatusWriter? statusWriter = null,
    TimeSpan? heartbeatInterval = null,
    ICapabilityRuleRepository? rules = null)
{
    private long _intervalTicks = interval.Ticks;

    private readonly List<IAgentCapability> _capabilities =
        capabilities.OrderBy(capability => capability.Kind).ToList();

    // Only used to end the loop's waiting and scheduling; capability runs get the host token.
    private readonly CancellationTokenSource _stop = new();
    private readonly object _statusLock = new();
    private volatile string? _lastName;
    private string? _currentIssue;
    private AgentCapabilityKind? _currentCapability;
    // The capability being polled; only reported as working once it claims an issue.
    private AgentCapabilityKind? _polling;
    // DFAI-268: the issue claimed by the running capability (kept after release) and whether it reported an error.
    private string? _lastClaimedIssue;
    private bool _errorReported;

    public long AgentId => agentId;

    /// <summary>
    /// Pause between cycles. May be changed while the loop runs: the new value applies from the next wait, a
    /// wait or cycle in progress is not interrupted.
    /// </summary>
    public TimeSpan Interval
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _intervalTicks));
        set => Interlocked.Exchange(ref _intervalTicks, value.Ticks);
    }

    public bool StopRequested => _stop.IsCancellationRequested;

    /// <summary>Asks the loop to end after the run in progress. Does not interrupt a run.</summary>
    public void Stop() => _stop.Cancel();

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        while (!cancellationToken.IsCancellationRequested && !StopRequested)
        {
            try
            {
                await RunCycleAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Runs outside the cycle's scope, so add the last known name here.
                using var scope = AgentLog.BeginScope(_lastName);
                AgentLog.LogOutput(DFLogLevel.ERROR, "AgentLoop", $"Agent {agentId} cycle failed: {exception.Message}");
            }

            try
            {
                await Task.Delay(Interval, linked.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        if (StopRequested && !cancellationToken.IsCancellationRequested)
        {
            WriteStatus(AgentState.Disabled, null, null);
        }
    }

    /// <summary>Why a cycle is skipped; disabled takes priority over paused, then the legacy model pause.</summary>
    internal static string SkipReason(AgentDefinition agent) =>
        agent.ProviderDisabled ? $"provider '{agent.LlmProvider}' is disabled"
        : agent.ProviderPaused ? $"provider '{agent.LlmProvider}' is paused"
        : agent.ProviderAutoPaused
            ? string.IsNullOrEmpty(agent.ProviderAutoPauseReason)
                ? $"provider '{agent.LlmProvider}' is auto-paused"
                : $"provider '{agent.LlmProvider}' is auto-paused ({agent.ProviderAutoPauseReason})"
        : $"model '{agent.LlmModel}' is paused";

    /// <summary>Runs a single cycle. Returns false when the agent was idle (disabled or deleted).</summary>
    public async Task<bool> RunCycleAsync(CancellationToken cancellationToken)
    {
        var agent = repository.GetAgent(agentId);
        if (agent is null || agent.Deleted || !agent.Enabled)
        {
            WriteStatus(AgentState.Disabled, null, null);
            return false;
        }

        _lastName = agent.Name;
        using var nameScope = AgentLog.BeginScope(agent.Name);
        var enabled = repository.GetEnabledCapabilities(agentId);
        // Compatibility: legacy llm_models.status = 'paused' rows are still treated as paused until migrated.
        var legacyModelPaused = string.Equals(agent.LlmModelStatus?.Trim(), "paused", StringComparison.OrdinalIgnoreCase);
        if (agent.ProviderDisabled || agent.ProviderPaused || agent.ProviderAutoPaused || legacyModelPaused)
        {
            // Not a failure: nothing is claimed (fallback models included), so work resumes once the provider
            // or model is unpaused. Checked at the start of each cycle; a task already running is not interrupted.
            var reason = SkipReason(agent);
            AgentLog.LogOutput(
                DFLogLevel.INFO, "AgentLoop",
                $"Agent '{agent.Name}' skipped: {reason}; will retry next cycle");
            WriteStatus(AgentState.Idle, null, null);
            return true;
        }

        if (agent.ModelInactive)
        {
            var modelLabel = string.IsNullOrWhiteSpace(agent.LlmModel) ? "provider default" : agent.LlmModel;
            var message = $"Model '{modelLabel}' ({agent.LlmProvider}) is inactive; the run was not started";
            AgentLog.LogOutput(DFLogLevel.ERROR, "AgentLoop", $"Agent {agentId}: {message}");
            foreach (var capability in _capabilities.Where(capability => enabled.Contains(capability.Kind)))
            {
                ReportError(capability.Kind, null, message);
            }

            WriteStatus(AgentState.Error, null, null);
            return true;
        }

        // A failed rules read fails the cycle (retried next cycle) instead of running prompts without their rules.
        var context = new AgentContext(agent, repository.GetProjectKeys(agentId), new StatusClaimLock(this, claimLock),
            new ErrorSink(this), rules?.Load());
        WriteStatus(AgentState.Idle, null, null);
        foreach (var capability in _capabilities.Where(capability => enabled.Contains(capability.Kind)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (StopRequested)
            {
                // Stop was requested while an earlier capability ran; let that run finish but start no more.
                break;
            }

            using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var heartbeatTask = RunHeartbeatAsync(heartbeat.Token);
            var failed = false;
            lock (_statusLock)
            {
                _polling = capability.Kind;
                _lastClaimedIssue = null;
                _errorReported = false;
            }

            try
            {
                await capability.RunCycleAsync(context, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // One failing capability must not starve the others. Capability-local
                // cancellations (e.g. HttpClient timeouts) are treated as failures; only
                // host cancellation propagates.
                failed = true;
                string? issue;
                lock (_statusLock)
                {
                    issue = _lastClaimedIssue;
                }

                ReportError(capability.Kind, issue, exception.Message);
                AgentLog.LogOutput(
                    DFLogLevel.ERROR, "AgentLoop",
                    $"Agent {agentId} capability {capability.Kind} failed: {exception.Message}");
            }
            finally
            {
                heartbeat.Cancel();
                await heartbeatTask;
                lock (_statusLock)
                {
                    _polling = null;
                }
            }

            WriteStatus(failed ? AgentState.Error : AgentState.Idle, null, failed ? capability.Kind : null);
            bool reported;
            lock (_statusLock)
            {
                reported = _errorReported;
            }

            if (!failed && !reported)
            {
                ClearError(capability.Kind);
            }
        }

        return true;
    }

    private async Task RunHeartbeatAsync(CancellationToken token)
    {
        if (statusWriter is null)
        {
            return;
        }

        var period = heartbeatInterval ?? Interval;
        try
        {
            while (true)
            {
                await Task.Delay(period, token);
                try
                {
                    statusWriter.Heartbeat(agentId);
                }
                catch (Exception exception)
                {
                    LogStatusFailure(exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void WriteStatus(AgentState state, string? issueKey, AgentCapabilityKind? capability)
    {
        if (statusWriter is null)
        {
            return;
        }

        try
        {
            lock (_statusLock)
            {
                _currentIssue = issueKey;
                _currentCapability = capability;
                statusWriter.Set(agentId, state, issueKey, capability);
            }
        }
        catch (Exception exception)
        {
            LogStatusFailure(exception);
        }
    }

    private void ReportError(AgentCapabilityKind capability, string? issueKey, string? message)
    {
        if (statusWriter is null)
        {
            return;
        }

        try
        {
            lock (_statusLock)
            {
                _errorReported = true;
                statusWriter.RecordError(
                    agentId, capability, issueKey ?? _lastClaimedIssue, ErrorMessageSanitizer.Clean(message));
            }
        }
        catch (Exception exception)
        {
            LogStatusFailure(exception);
        }
    }

    private void ClearError(AgentCapabilityKind capability)
    {
        if (statusWriter is null)
        {
            return;
        }

        try
        {
            statusWriter.ClearError(agentId, capability);
        }
        catch (Exception exception)
        {
            LogStatusFailure(exception);
        }
    }

    private void IssueClaimed(string? issueKey)
    {
        if (issueKey is not null)
        {
            lock (_statusLock)
            {
                _lastClaimedIssue = issueKey;
            }
        }

        AgentCapabilityKind? capability;
        lock (_statusLock)
        {
            capability = _polling;
        }

        // Only update while a capability is running; the claim handle may be disposed after the run ends.
        if (capability is not null)
        {
            // Highlight the capability only while it holds a claim; a released claim returns to Idle.
            if (issueKey is null)
            {
                WriteStatus(AgentState.Idle, null, null);
            }
            else
            {
                WriteStatus(AgentState.Running, issueKey, capability);
            }
        }
    }

    private void LogStatusFailure(Exception exception)
    {
        // May run outside the cycle's scope (shutdown, disabled or deleted cycles), so fall back to the last known name.
        using var scope = AgentLog.BeginScope(AgentLog.Current ?? _lastName);
        AgentLog.LogOutput(DFLogLevel.ERROR, "AgentLoop", $"Agent {agentId} status write failed: {exception.Message}");
    }

    private sealed class ErrorSink(AgentLoop loop) : IAgentErrorSink
    {
        public void Report(AgentCapabilityKind capability, string? issueKey, string? message) =>
            loop.ReportError(capability, issueKey, message);
    }

    /// <summary>Records the claimed issue as current_issue_key while the claim is held.</summary>
    private sealed class StatusClaimLock(AgentLoop loop, IAgentClaimLock inner) : IAgentClaimLock
    {
        public IDisposable? TryAcquire(long agentId, string issueKey)
        {
            var claim = inner.TryAcquire(agentId, issueKey);
            if (claim is null)
            {
                return null;
            }

            loop.IssueClaimed(issueKey);
            return new Release(loop, claim);
        }

        private sealed class Release(AgentLoop loop, IDisposable claim) : IDisposable
        {
            public void Dispose()
            {
                claim.Dispose();
                loop.IssueClaimed(null);
            }
        }
    }
}
