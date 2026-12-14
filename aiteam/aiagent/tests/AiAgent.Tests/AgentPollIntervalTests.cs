using AiAgent.Core;

namespace AiAgent.Tests;

public sealed class AgentPollIntervalTests
{
    private static AgentDefinition Def(long id, int seconds) =>
        new(id, "a" + id, "r", "b", "Claude", null, true, false, seconds);

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(60, 60)]
    [InlineData(86400, 86400)]
    [InlineData(999999, 86400)]
    public void PollIntervalIsClamped(int seconds, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), Def(1, seconds).PollInterval);

    [Fact]
    public void LoopIntervalCanBeUpdated()
    {
        var loop = new AgentLoop(1, new FakeRepository(), [], new NoLock(), TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(10), loop.Interval);
        loop.Interval = TimeSpan.FromSeconds(20);
        Assert.Equal(TimeSpan.FromSeconds(20), loop.Interval);
    }

    [Fact]
    public async Task ReconcileGivesEachAgentItsOwnIntervalAndUpdatesWithoutRestart()
    {
        var repo = new FakeRepository { Agent = Def(1, 60) };
        repo.Others.Add(Def(2, 600));
        var host = new AgentHost(repo, [], new NoLock(), TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource();
        host.Reconcile(cts.Token);

        Assert.Equal(TimeSpan.FromSeconds(60), host.LoopFor(1).Interval);
        Assert.Equal(TimeSpan.FromSeconds(600), host.LoopFor(2).Interval);

        var before = host.LoopFor(1);
        repo.Agent = Def(1, 1);
        host.Reconcile(cts.Token);
        Assert.Same(before, host.LoopFor(1));
        Assert.Equal(TimeSpan.FromSeconds(5), before.Interval);
        Assert.Equal(TimeSpan.FromSeconds(600), host.LoopFor(2).Interval);
        cts.Cancel();
        await Task.Delay(50);
    }
}
