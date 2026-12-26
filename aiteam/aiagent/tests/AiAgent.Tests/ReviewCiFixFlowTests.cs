using AiAgent.Capabilities.Review;

namespace AiAgent.Tests;

/// <summary>The CI fix path of <see cref="ReviewFixFlow"/>, with the fakes of the review comment tests.</summary>
public sealed partial class ReviewCapabilityTests
{
    private const long Ci = CiFailurePolicy.CiAttemptId;

    private static IReadOnlyList<CiFailedCheck> RedBuild() =>
    [
        new CiFailedCheck(1, "build", "failure", CiFailureKind.Code,
            [new CiAnnotation("src/a.cs", 3, "failure", "CS1002: ; expected")], "", "error CS1002") { IsActionsJob = true }
    ];

    [Fact]
    public async Task CiFixWithinTheAllowedFilesIsCommittedAndPushedAndStaysPending()
    {
        var git = new FakeGit(["src/a.cs"]);
        var store = new FakeStore();
        var runner = new FakeRunner();

        var result = await Flow(runner, git, store, new FakeCommands())
            .FixCiFailureAsync(Pr(), "aiagent/x", RedBuild(), ["src/a.cs", "src/b.cs"], 2, "/w/checkout", CancellationToken.None);

        Assert.Equal(FixOutcome.Pushed, result.Outcome);
        Assert.Contains("<untrusted_ci_output>", Assert.Single(runner.Prompts));
        var commit = Assert.Single(git.Calls, c => c[0] == "commit");
        Assert.StartsWith("DFAI-1: Fix failing CI check(s) build", commit[^1]);
        Assert.Single(git.Calls, c => c[0] == "push");
        Assert.Equal(1, store.Attempts[Ci]);
        Assert.Equal("Pending", store.Statuses[Ci]);
    }

    [Fact]
    public async Task CiFixThatEditsTheWorkflowIsDiscardedAndCountsAnAttempt()
    {
        var git = new FakeGit(["src/a.cs", ".github/workflows/ci.yml"]);
        var store = new FakeStore();

        var result = await Flow(new FakeRunner(), git, store, new FakeCommands())
            .FixCiFailureAsync(Pr(), "aiagent/x", RedBuild(), ["src/a.cs"], 2, "/w/checkout", CancellationToken.None);

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("Changes outside the allowed files were discarded: .github/workflows/ci.yml", result.Error);
        Assert.DoesNotContain(git.Calls, c => c[0] == "push");
        Assert.Equal(1, store.Attempts[Ci]);
        Assert.Equal("Pending", store.Statuses[Ci]);
    }

    [Fact]
    public async Task CiFixWithoutChangesIsAFailedAttemptAndTheLastOneMarksItFailed()
    {
        var store = new FakeStore { Attempts = { [Ci] = 1 } };

        var result = await Flow(new FakeRunner(), new FakeGit([]), store, new FakeCommands())
            .FixCiFailureAsync(Pr(), "aiagent/x", RedBuild(), ["src/a.cs"], 2, "/w/checkout", CancellationToken.None);

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Equal(2, store.Attempts[Ci]);
        Assert.Equal("Failed", store.Statuses[Ci]);
        Assert.Contains("the runner made no changes", store.Errors[Ci]);
    }

    [Fact]
    public async Task CiFixAtTheAttemptLimitIsSkippedWithoutRunningTheRunner()
    {
        var runner = new FakeRunner();
        var store = new FakeStore { Attempts = { [Ci] = 2 } };

        var result = await Flow(runner, new FakeGit(["src/a.cs"]), store, new FakeCommands())
            .FixCiFailureAsync(Pr(), "aiagent/x", RedBuild(), ["src/a.cs"], 2, "/w/checkout", CancellationToken.None);

        Assert.Equal(FixOutcome.Skipped, result.Outcome);
        Assert.Equal(0, runner.Runs);
    }

    [Fact]
    public async Task CiFixNeverPushesToAProtectedBranch()
    {
        var runner = new FakeRunner();
        var store = new FakeStore();

        var result = await Flow(runner, new FakeGit(["src/a.cs"]), store, new FakeCommands())
            .FixCiFailureAsync(Pr(), "main", RedBuild(), ["src/a.cs"], 2, "/w/checkout", CancellationToken.None);

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Equal(0, runner.Runs);
        Assert.Equal("Failed", store.Statuses[Ci]);
    }
}
