using AiAgent.GitHub;

namespace AiAgent.Tests;

public sealed class GitHubCoreEdgeTests
{
    [Fact]
    public void BranchNameGeneratesASuffixAndTruncatesLongSummaries()
    {
        var name = GitHubCore.BranchName("DFAI-1", new string('x', 60) + " tail");
        Assert.StartsWith("aiagent/DFAI-1-" + new string('x', 40) + "-", name);
        Assert.Equal(8, name[(name.LastIndexOf('-') + 1)..].Length);
        Assert.StartsWith("aiagent/DFAI-1-", GitHubCore.BranchName("DFAI-1", "!!!"));
    }

    [Fact]
    public void ParseOwnerAndRepositoryRejectsOtherUrlShapes()
    {
        Assert.Equal(("o", "r"), GitHubCore.ParseOwnerAndRepository(new Uri("https://github.com/o/r.git")));
        Assert.Throws<InvalidOperationException>(() =>
            GitHubCore.ParseOwnerAndRepository(new Uri("https://github.com/o/r/extra")));
    }
}
