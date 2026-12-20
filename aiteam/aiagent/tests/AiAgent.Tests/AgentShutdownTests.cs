using AiAgent.Core;

namespace AiAgent.Tests;

public sealed class AgentShutdownTests
{
    private sealed class FakeShutdown : IShutdownRepository
    {
        private readonly object _gate = new();
        public DateTime StartedAt { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public DateTime? RequestedAt { get; set; }
        public volatile bool Paused;
        public bool ThrowOnPause { get; set; }
        public int PauseThrowCalls;
        private readonly List<string> _states = [];
        public List<string> States { get { lock (_gate) return [.. _states]; } }
        public bool Restarted { get; private set; }
        public string State { get; private set; } = "";
        public bool Throw { get; set; }
        public int ThrowCalls;

        private void Check()
        {
            if (Throw)
            {
                Interlocked.Increment(ref ThrowCalls);
                throw new InvalidOperationException("db down");
            }
        }

        public DateTime RegisterInstance(string instance)
        {
            Check();
            lock (_gate) { State = "Running"; return StartedAt; }
        }

        public void MarkRestartedIfPending(DateTime startedAt)
        {
            Check();
            lock (_gate)
            {
                if (RequestedAt is { } requested && requested < startedAt && !Restarted) Restarted = true;
            }
        }

        public void Heartbeat(string instance, string state)
        {
            Check();
            lock (_gate) { State = state; _states.Add(state); }
        }

        public bool IsPaused()
        {
            Check();
            if (ThrowOnPause)
            {
                Interlocked.Increment(ref PauseThrowCalls);
                throw new InvalidOperationException("pause query failed");
            }

            return Paused;
        }

        public string Current { get { lock (_gate) return State; } }
    }

    private sealed class BlockingCapability : IAgentCapability
    {
        public AgentCapabilityKind Kind => AgentCapabilityKind.Jira;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled;
        public bool Completed;

        public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
                Completed = true;
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }
    }

    private static AgentHost Host(
        FakeRepository repo, IEnumerable<IAgentCapability> capabilities, FakeShutdown shutdown, TimeSpan? grace = null) =>
        new(repo, capabilities, new NoLock(), TimeSpan.FromMilliseconds(10), shutdown: shutdown,
            instanceName: "test", shutdownGrace: grace);

    private static async Task<T> Within<T>(Task<T> task) => await task.WaitAsync(TimeSpan.FromSeconds(10));

    private static async Task Within(Task task) => await task.WaitAsync(TimeSpan.FromSeconds(10));

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task PauseStopsLoopsStartsNoneAndHostKeepsRunning()
    {
        var repo = new FakeRepository { Capabilities = [AgentCapabilityKind.Jira] };
        var capability = new BlockingCapability();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [capability], shutdown, TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Within(capability.Started.Task);
        shutdown.Paused = true;
        await Until(() => shutdown.Current == "ShuttingDown");
        Assert.True(host.Paused);
        capability.Release.SetResult();
        await Until(() => shutdown.Current == "Paused");
        await Task.Delay(100);
        Assert.False(run.IsCompleted);
        Assert.Equal("Paused", shutdown.Current);
        Assert.True(capability.Completed);
        cts.Cancel();
        await Within(run);
        Assert.Equal("Stopped", shutdown.Current);
    }

    [Fact]
    public async Task InstanceStartingDuringPauseClaimsNothingAndReportsPaused()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { Paused = true };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Until(() => shutdown.Current == "Paused");
        await Task.Delay(100);
        Assert.DoesNotContain("Running", shutdown.States);
        Assert.DoesNotContain("ShuttingDown", shutdown.States);
        Assert.Throws<KeyNotFoundException>(() => host.LoopFor(1));
        cts.Cancel();
        await Within(run);
    }

    [Fact]
    public async Task ClearingThePauseStartsLoopsAgainInTheSameRun()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { Paused = true };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Until(() => shutdown.Current == "Paused");
        shutdown.Paused = false;
        await Until(() => shutdown.Current == "Running" && !host.Paused);
        await Until(() => { try { host.LoopFor(1); return true; } catch (KeyNotFoundException) { return false; } });
        Assert.False(run.IsCompleted);
        cts.Cancel();
        await Within(run);
    }

    [Fact]
    public async Task GraceExpiryCancelsWorkAndLoopsAfterResumeAreNotCancelled()
    {
        var repo = new FakeRepository { Capabilities = [AgentCapabilityKind.Jira] };
        var first = new BlockingCapability();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [first], shutdown, TimeSpan.FromMilliseconds(200));
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Within(first.Started.Task);
        shutdown.Paused = true;
        await Until(() => first.Cancelled);
        await Until(() => shutdown.Current == "Paused");
        Assert.False(run.IsCompleted);

        shutdown.Paused = false;
        await Until(() => shutdown.Current == "Running");
        await Task.Delay(500);
        Assert.False(run.IsCompleted);
        Assert.True(first.Started.Task.IsCompleted);
        cts.Cancel();
        await Within(run);
    }

    [Fact]
    public async Task LoopStartedAfterResumeGetsFreshToken()
    {
        var repo = new FakeRepository { Capabilities = [AgentCapabilityKind.Jira] };
        var capability = new BlockingCapability();
        var shutdown = new FakeShutdown { Paused = true };
        var host = Host(repo, [capability], shutdown, TimeSpan.FromMilliseconds(100));
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Until(() => shutdown.Current == "Paused");
        await Task.Delay(300); // longer than the grace
        shutdown.Paused = false;
        await Within(capability.Started.Task);
        await Task.Delay(300);
        Assert.False(capability.Cancelled);
        capability.Release.SetResult();
        await Until(() => capability.Completed);
        cts.Cancel();
        await Within(run);
    }

    [Fact]
    public async Task PauseCheckErrorsAreLoggedAndKeepPreviousState()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { Paused = true };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Until(() => host.Paused);
        shutdown.ThrowOnPause = true;
        await Until(() => shutdown.PauseThrowCalls > 2);
        Assert.False(run.IsCompleted);
        Assert.True(host.Paused);
        cts.Cancel();
        await Within(run);
    }

    [Fact]
    public async Task CancellingTheOuterTokenWritesStopped()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Until(() => shutdown.Current == "Running");
        cts.Cancel();
        await Within(run);
        Assert.Equal("Stopped", shutdown.Current);
    }

    [Fact]
    public async Task OlderRequestIsIgnoredAndMarkedRestarted()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { RequestedAt = new DateTime(2026, 1, 1, 11, 0, 0, DateTimeKind.Utc) };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Task.Delay(150);
        Assert.False(run.IsCompleted);
        Assert.False(host.Paused);
        Assert.True(shutdown.Restarted);
        Assert.Equal("Running", shutdown.Current);
        cts.Cancel();
        await Within(run);
        Assert.Equal("Stopped", shutdown.Current);
    }

    [Fact]
    public async Task DatabaseErrorsDoNotEndTheHost()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { Throw = true };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Task.Delay(200);
        Assert.False(run.IsCompleted);
        Assert.True(shutdown.ThrowCalls > 1, "registration is retried every cycle");
        Assert.False(host.Paused);

        shutdown.Throw = false;
        shutdown.Paused = true;
        await Until(() => host.Paused);
        Assert.False(run.IsCompleted);
        cts.Cancel();
        await Within(run);
        Assert.Equal("Stopped", shutdown.Current);
    }
}
