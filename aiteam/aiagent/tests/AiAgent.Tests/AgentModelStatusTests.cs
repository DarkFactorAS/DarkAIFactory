using AiAgent.Core;

namespace AiAgent.Tests;

public class AgentModelStatusTests
{
    private static (AgentLoop Loop, List<AgentCapabilityKind> Ran, FakeStatusWriter Writer) Build(string? status, bool providerPaused = false, bool providerDisabled = false)
    {
        var repository = new FakeRepository
        {
            Agent = new AgentDefinition(1, "a", "r", "b", "Claude", "m1", true, false, 30, status, providerPaused, providerDisabled),
            Capabilities = [AgentCapabilityKind.Jira],
        };
        var ran = new List<AgentCapabilityKind>();
        var writer = new FakeStatusWriter();
        var loop = new AgentLoop(
            1, repository, [new FakeCapability(AgentCapabilityKind.Jira, ran)], new TrackingClaimLock(),
            TimeSpan.FromSeconds(30), writer);
        return (loop, ran, writer);
    }

    [Theory]
    [InlineData("active")]
    [InlineData(null)]
    public async Task ActiveModelRuns(string? status)
    {
        var (loop, ran, writer) = Build(status);
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.Equal([AgentCapabilityKind.Jira], ran);
        Assert.Empty(writer.Errors);
    }

    [Fact]
    public async Task PausedProviderSkipsRunWithoutError()
    {
        var (loop, ran, writer) = Build("active", providerPaused: true);
        Assert.True(await loop.RunCycleAsync(CancellationToken.None));
        Assert.Empty(ran);
        Assert.Empty(writer.Errors);
    }

    [Theory]
    [InlineData(false, "is disabled")]
    [InlineData(true, "is disabled")]
    public async Task DisabledProviderSkipsRunWithoutError(bool paused, string expected)
    {
        var (loop, ran, writer) = Build("active", providerPaused: paused, providerDisabled: true);
        Assert.True(await loop.RunCycleAsync(CancellationToken.None));
        Assert.Empty(ran);
        Assert.Empty(writer.Errors);
        var agent = new AgentDefinition(1, "a", "r", "b", "Claude", "m1", true, false, 30, "active", paused, true);
        Assert.Contains(expected, AgentLoop.SkipReason(agent));
    }

    [Fact]
    public async Task AutoPausedProviderSkipsRunWithoutError()
    {
        var repository = new FakeRepository
        {
            Agent = new AgentDefinition(1, "a", "r", "b", "Claude", "m1", true, false, 30, "active",
                ProviderAutoPaused: true, ProviderAutoPauseReason: "Claude weekly 93%"),
            Capabilities = [AgentCapabilityKind.Jira],
        };
        var ran = new List<AgentCapabilityKind>();
        var writer = new FakeStatusWriter();
        var loop = new AgentLoop(
            1, repository, [new FakeCapability(AgentCapabilityKind.Jira, ran)], new TrackingClaimLock(),
            TimeSpan.FromSeconds(30), writer);
        Assert.True(await loop.RunCycleAsync(CancellationToken.None));
        Assert.Empty(ran);
        Assert.Empty(writer.Errors);
    }

    [Fact]
    public void SkipReasonTexts()
    {
        AgentDefinition A(bool paused, bool auto, string? reason, bool disabled = false) =>
            new(1, "a", "r", "b", "Claude", "m1", true, false, 30, "active", paused, disabled, auto, reason);
        Assert.Equal("provider 'Claude' is auto-paused (Claude weekly 93%)", AgentLoop.SkipReason(A(false, true, "Claude weekly 93%")));
        Assert.Equal("provider 'Claude' is auto-paused", AgentLoop.SkipReason(A(false, true, null)));
        Assert.Equal("provider 'Claude' is auto-paused", AgentLoop.SkipReason(A(false, true, "")));
        Assert.Equal("provider 'Claude' is paused", AgentLoop.SkipReason(A(true, true, "x")));
        Assert.Equal("provider 'Claude' is disabled", AgentLoop.SkipReason(A(true, true, "x", true)));
    }

    [Fact]
    public async Task NeitherPausedNorDisabledRuns()
    {
        var (loop, ran, _) = Build("active", providerPaused: false, providerDisabled: false);
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.Equal([AgentCapabilityKind.Jira], ran);
    }

    [Fact]
    public async Task UnpausedProviderResumesNextCycle()
    {
        var repository = new FakeRepository
        {
            Agent = new AgentDefinition(1, "a", "r", "b", "Claude", "m1", true, false, 30, "active", true),
            Capabilities = [AgentCapabilityKind.Jira],
        };
        var ran = new List<AgentCapabilityKind>();
        var loop = new AgentLoop(
            1, repository, [new FakeCapability(AgentCapabilityKind.Jira, ran)], new TrackingClaimLock(),
            TimeSpan.FromSeconds(30), new FakeStatusWriter());
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.Empty(ran);
        repository.Agent = repository.Agent with { ProviderPaused = false };
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.Equal([AgentCapabilityKind.Jira], ran);
    }

    [Fact]
    public async Task InactiveModelFailsWithClearError()
    {
        var (loop, ran, writer) = Build("inactive");
        await loop.RunCycleAsync(CancellationToken.None);
        Assert.Empty(ran);
        var error = Assert.Single(writer.Errors);
        Assert.Contains("m1", error.Message);
        Assert.Contains("inactive", error.Message);
    }
}
