using AiAgent.Core;

namespace AiAgent.Tests;

[Collection("LogRedactor")]
public sealed class AgentLogTests : IDisposable
{
    public AgentLogTests() => LogRedactor.ResetForTests();

    public void Dispose() => LogRedactor.ResetForTests();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Format_WithoutName_AddsOnlyProgramTag(string? name) =>
        Assert.Equal("[aiagent] msg", AgentLog.Format(name, "msg"));

    [Fact]
    public void Format_WithName_AddsProgramTagAndName() =>
        Assert.Equal("[aiagent][ReviewerBot] msg", AgentLog.Format("ReviewerBot", "msg"));

    [Fact]
    public void Prepare_MasksRegisteredSecret()
    {
        const string secret = "s3cr3t-token-value-XYZ";
        LogRedactor.RegisterSecret(secret);
        var line = AgentLog.Prepare("ReviewerBot", $"using {secret} now");
        Assert.DoesNotContain(secret, line);
        Assert.StartsWith("[aiagent][ReviewerBot] ", line);
    }

    [Fact]
    public void NestedScopes_RestorePreviousName()
    {
        Assert.Null(AgentLog.Current);
        using (AgentLog.BeginScope("outer"))
        {
            using (AgentLog.BeginScope("inner"))
            {
                Assert.Equal("inner", AgentLog.Current);
            }

            Assert.Equal("outer", AgentLog.Current);
        }

        Assert.Null(AgentLog.Current);
    }

    [Fact]
    public async Task ConcurrentScopes_SeeOnlyOwnName()
    {
        async Task<string?> Run(string name)
        {
            using var scope = AgentLog.BeginScope(name);
            await Task.Delay(30);
            return AgentLog.Current;
        }

        var results = await Task.WhenAll(Task.Run(() => Run("A")), Task.Run(() => Run("B")));
        Assert.Equal("A", results[0]);
        Assert.Equal("B", results[1]);
    }
}
