using AiAgent.Core;

namespace AiAgent.Tests;

public class AgentModelStatusTests
{
    private static (AgentLoop Loop, List<AgentCapabilityKind> Ran, FakeStatusWriter Writer) Build(string? status)
    {
        var repository = new FakeRepository
        {
            Agent = new AgentDefinition(1, "a", "r", "b", "Claude", "m1", true, false, 30, status),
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
    public async Task PausedModelSkipsRunWithoutError()
    {
        var (loop, ran, writer) = Build("paused");
        Assert.True(await loop.RunCycleAsync(CancellationToken.None));
        Assert.Empty(ran);
        Assert.Empty(writer.Errors);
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
