using AiAgent.Core;

namespace AiAgent.Tests;

public sealed class AgentShutdownTests
{
    private sealed class FakeShutdown : IShutdownRepository
    {
        private readonly object _gate = new();
        public DateTime StartedAt { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public DateTime? RequestedAt { get; set; }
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
            lock (_gate) State = state;
        }

        public bool IsShutdownRequested(DateTime startedAt)
        {
            Check();
            lock (_gate) return !Restarted && RequestedAt is { } requested && requested > startedAt;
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

    [Fact]
    public async Task NewerRequestStopsLoopsAndHostReturnsStopped()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!host.ShutdownRequested && DateTime.UtcNow < until)
        {
            shutdown.RequestedAt = shutdown.StartedAt.AddMinutes(1);
            await Task.Delay(10);
        }

        await Within(run);
        Assert.True(host.ShutdownRequested);
        Assert.Equal("Stopped", shutdown.Current);
        Assert.False(cts.IsCancellationRequested);
    }

    [Fact]
    public void NoNewLoopsStartWhileShuttingDown()
    {
        var repo = new FakeRepository();
        var shutdown = new FakeShutdown { RequestedAt = new DateTime(2026, 1, 1, 13, 0, 0, DateTimeKind.Utc) };
        var host = Host(repo, [], shutdown);
        using var cts = new CancellationTokenSource();
        // A host that is not shutting down starts the loop; a shutting-down one must not.
        Assert.Equal([1L], host.Reconcile(cts.Token));
        var other = Host(repo, [], shutdown);
        typeof(AgentHost).GetField("_shuttingDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(other, true);
        Assert.Empty(other.Reconcile(cts.Token));
        cts.Cancel();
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
        Assert.False(host.ShutdownRequested);
        Assert.True(shutdown.Restarted);
        Assert.Equal("Running", shutdown.Current);
        cts.Cancel();
        await Within(run);
        Assert.Equal("Stopped", shutdown.Current);
    }

    [Fact]
    public async Task BlockedRunIsCancelledAfterGrace()
    {
        var repo = new FakeRepository { Capabilities = [AgentCapabilityKind.Jira] };
        var capability = new BlockingCapability();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [capability], shutdown, TimeSpan.FromMilliseconds(200));
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Within(capability.Started.Task);
        shutdown.RequestedAt = shutdown.StartedAt.AddMinutes(1);

        await Within(run);
        Assert.True(capability.Cancelled);
        Assert.True(host.ShutdownRequested);
        Assert.Equal("Stopped", shutdown.Current);
    }

    [Fact]
    public async Task RunFinishingWithinGraceIsNotCancelled()
    {
        var repo = new FakeRepository { Capabilities = [AgentCapabilityKind.Jira] };
        var capability = new BlockingCapability();
        var shutdown = new FakeShutdown();
        var host = Host(repo, [capability], shutdown, TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();
        var run = host.RunAsync(cts.Token);
        await Within(capability.Started.Task);
        shutdown.RequestedAt = shutdown.StartedAt.AddMinutes(1);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!host.ShutdownRequested && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.True(host.ShutdownRequested);
        Assert.False(run.IsCompleted);
        capability.Release.SetResult();

        await Within(run);
        Assert.True(capability.Completed);
        Assert.False(capability.Cancelled);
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
        Assert.False(host.ShutdownRequested);

        // Registration succeeds again; a request newer than the start is then applied.
        shutdown.Throw = false;
        shutdown.RequestedAt = shutdown.StartedAt.AddMinutes(1);
        await Within(run);
        Assert.True(host.ShutdownRequested);
        Assert.Equal("Stopped", shutdown.Current);
    }
}
