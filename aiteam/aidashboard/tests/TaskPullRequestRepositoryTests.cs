using AiDashboard.Agents;
using AiDashboard.Tasks;

namespace AiDashboard.Tests;

public sealed class TaskPullRequestRepositoryTests
{
    private const string Sha = "ABCDEF0123456789abcdef0123456789ABCDEF01";

    private static TaskPullRequestRow Row(
        string repo = "https://github.com/o/r", string state = "Merged", string? sha = Sha, string? baseRef = "main",
        string? prUrl = null) =>
        new(3, prUrl ?? "https://github.com/o/r/pull/3", repo, state, sha, baseRef);

    [Fact]
    public void Sql_filters_by_key_and_orders_by_number_then_id()
    {
        Assert.Contains("WHERE jira_key = @key", TaskPullRequestRepository.Sql);
        Assert.Contains("ORDER BY pr_number, id", TaskPullRequestRepository.Sql);
    }

    [Theory]
    [InlineData("https://github.com/o/r.git")]
    [InlineData("https://github.com/o/r/")]
    [InlineData("  https://GitHub.com/o/r.GIT  ")]
    public void GitHub_urls_are_normalized(string url)
    {
        var dto = TaskPullRequestLinks.ToDto(Row(url));
        Assert.Equal("https://github.com/o/r", dto.RepositoryUrl);
        Assert.Equal("o/r", dto.RepositoryName);
        Assert.Equal("https://github.com/o/r/pull/3", dto.PrUrl);
    }

    [Theory]
    [InlineData("https://gitlab.com/o/r")]
    [InlineData("http://github.com/o/r")]
    [InlineData("https://github.com.evil.com/o/r")]
    [InlineData("https://github.com/o/r/x")]
    [InlineData("https://github.com/o")]
    [InlineData("https://github.com:8443/o/r")]
    public void Non_github_urls_have_no_links(string url)
    {
        var dto = TaskPullRequestLinks.ToDto(Row(url));
        Assert.Null(dto.RepositoryUrl);
        Assert.Null(dto.PrUrl);
        Assert.Null(dto.CommitUrl);
        Assert.Null(dto.MergeCommitSha);
        Assert.Equal(url, dto.RepositoryName);
    }

    [Fact]
    public void Merged_into_main_with_valid_sha_has_commit_link()
    {
        var dto = TaskPullRequestLinks.ToDto(Row());
        Assert.Equal(Sha.ToLowerInvariant(), dto.MergeCommitSha);
        Assert.Equal("https://github.com/o/r/commit/" + Sha.ToLowerInvariant(), dto.CommitUrl);
        Assert.Equal("Merged", dto.State);
        Assert.Equal(3, dto.PrNumber);
    }

    [Fact]
    public void Merged_into_another_branch_keeps_pr_link_only()
    {
        var dto = TaskPullRequestLinks.ToDto(Row(baseRef: "develop"));
        Assert.Null(dto.MergeCommitSha);
        Assert.Null(dto.CommitUrl);
        Assert.NotNull(dto.PrUrl);
    }

    [Theory]
    [InlineData("Merged", null, "main")]
    [InlineData("Open", Sha, "main")]
    [InlineData("Merged", "xyz", "main")]
    [InlineData("Merged", Sha, null)]
    [InlineData("Merged", Sha, "Main")]
    public void No_sha_unless_merged_into_main_with_valid_sha(string state, string? sha, string? baseRef)
    {
        var dto = TaskPullRequestLinks.ToDto(Row(state: state, sha: sha, baseRef: baseRef));
        Assert.Null(dto.MergeCommitSha);
        Assert.Null(dto.CommitUrl);
    }

    [Fact]
    public void Pr_url_of_another_repository_is_dropped()
    {
        var dto = TaskPullRequestLinks.ToDto(Row(prUrl: "https://github.com/x/y/pull/3"));
        Assert.Null(dto.PrUrl);
        Assert.Equal("https://github.com/o/r", dto.RepositoryUrl);
    }
}
