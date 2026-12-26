using System.Net;
using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Tests;

public sealed class ScrumMasterCoverageTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static AgentPullRequestRecord Pr(string repo) => new(1, "DFAI-1", repo, 7, repo + "/pull/7");

    [Fact]
    public void ConfigFromUsesTrimmedTokenAndLabelOverrides()
    {
        var settings = new IntegrationSettings { GitHub = new GitHubSettings { GitHubRepositoryToken = "  tok " } };
        var labels = new WorkflowLabels("aiagent", new Dictionary<string, string> { ["IgnoredLabel"] = "ign" });

        var config = ScrumMasterConfig.From([], settings, labels);

        Assert.Equal("tok", config.GitHubToken);
        Assert.Equal("ign", config.IgnoredLabel);
        Assert.Equal("aiagent-failed", config.FailureLabel);
        Assert.Equal(TaskFlowSteps.Done, config.DoneStep);
        Assert.Empty(config.AutomaticMoves);
    }

    [Theory]
    [InlineData("https://github.com/o/r.git", "https://github.com/o/r/pull/7", true)]
    [InlineData("https://github.com/o/r", "https://github.com/o/r/pull/7/", true)]
    [InlineData("https://github.com/o/r", "https://github.com/o/r/pull/8", false)]
    [InlineData("https://github.com/o/r", "http://github.com/o/r/pull/7", false)]
    [InlineData("https://github.com/o/r", "not a url", false)]
    [InlineData("https://github.com/o/r", "https://github.com/o/r/pull/7?x=1", false)]
    public void BelongsToRepositoryChecksUrl(string repo, string url, bool expected) =>
        Assert.Equal(expected, PullRequestTrackingRecovery.BelongsToRepository(new Uri(repo), url, 7));

    [Fact]
    public void ParsePullRequestNumberRejectsNonNumericUrl()
    {
        Assert.Equal(12, PullRequestTrackingRecovery.ParsePullRequestNumber("https://github.com/o/r/pull/12/"));
        Assert.Throws<InvalidDataException>(() => PullRequestTrackingRecovery.ParsePullRequestNumber("https://github.com/o/r/pull/x"));
    }

    [Theory]
    [InlineData("{\"merged\":true}", true)]
    [InlineData("{\"merged\":false}", false)]
    [InlineData("{}", false)]
    public async Task MergeCheckerReadsMergedFlag(string body, bool expected)
    {
        var handler = new StubHandler(HttpStatusCode.OK, body);

        var merged = await new GitHubMergeChecker(handler).IsMergedAsync("tok", Pr("https://github.com/o/r.git"), default);

        Assert.Equal(expected, merged);
        Assert.Equal("/repos/o/r/pulls/7", handler.Request!.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("tok", handler.Request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task MergeCheckerRejectsMissingTokenBadUrlAndFailedResponse()
    {
        var ok = new GitHubMergeChecker(new StubHandler(HttpStatusCode.OK, "{}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ok.IsMergedAsync(" ", Pr("https://github.com/o/r"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ok.IsMergedAsync("t", Pr("https://gitlab.com/o/r"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ok.IsMergedAsync("t", Pr("https://github.com/o"), default));
        var failing = new GitHubMergeChecker(new StubHandler(HttpStatusCode.NotFound, "{}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.IsMergedAsync("t", Pr("https://github.com/o/r"), default));
    }

    private const string Sha = "0123456789abcdef0123456789ABCDEF01234567";

    [Fact]
    public async Task GetMergeCommitReadsShaAndBaseRefAndUsesGitUrlPath()
    {
        var handler = new StubHandler(HttpStatusCode.OK, $"{{\"merge_commit_sha\":\"{Sha}\",\"base\":{{\"ref\":\"main\"}}}}");

        var result = await new GitHubMergeChecker(handler).GetMergeCommitAsync("tok", Pr("https://github.com/o/r.git"), default);

        Assert.Equal(new PullRequestMergeCommit(Sha, "main"), result);
        Assert.Equal("/repos/o/r/pulls/7", handler.Request!.RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData("{\"merge_commit_sha\":null,\"base\":{\"ref\":\"main\"}}", null, "main")]
    [InlineData("{\"merge_commit_sha\":\"abc\",\"base\":{\"ref\":\"main\"}}", null, "main")]
    [InlineData("{\"merge_commit_sha\":\"0123456789abcdef0123456789ABCDEF01234567\"}", Sha, null)]
    public async Task GetMergeCommitHandlesNullInvalidAndMissingFields(string body, string? sha, string? baseRef)
    {
        var result = await new GitHubMergeChecker(new StubHandler(HttpStatusCode.OK, body))
            .GetMergeCommitAsync("t", Pr("https://github.com/o/r"), default);

        Assert.Equal(new PullRequestMergeCommit(sha, baseRef), result);
    }

    [Fact]
    public async Task GetMergeCommitReturnsNullOn404ThrowsOn500AndEmptyToken()
    {
        var notFound = new GitHubMergeChecker(new StubHandler(HttpStatusCode.NotFound, "{}"));
        Assert.Null(await notFound.GetMergeCommitAsync("t", Pr("https://github.com/o/r"), default));
        var failing = new GitHubMergeChecker(new StubHandler(HttpStatusCode.InternalServerError, "{}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.GetMergeCommitAsync("t", Pr("https://github.com/o/r"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.GetMergeCommitAsync("", Pr("https://github.com/o/r"), default));
    }
}
