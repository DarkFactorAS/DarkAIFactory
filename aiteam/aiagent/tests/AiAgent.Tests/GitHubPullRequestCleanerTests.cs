using System.Net;
using System.Text.Json;
using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;

namespace AiAgent.Tests;

public class GitHubPullRequestCleanerTests
{
    private static readonly AgentPullRequestRecord PullRequest =
        new(1, "DFAI-1", "https://github.com/o/r", 7, "https://github.com/o/r/pull/7");

    private const string Pulls = "/repos/o/r/pulls/7";
    private const string Repo = "/repos/o/r";
    private const string BaseQuery = "/repos/o/r/pulls?state=open&base=feature%2Fbranch&per_page=5";
    private const string HeadQuery = "/repos/o/r/pulls?state=open&head=o:feature%2Fbranch&per_page=100&page=";
    private const string Ref = "/repos/o/r/git/refs/heads/feature/branch";

    [Fact]
    public async Task OpenPullRequestIsClosedAndSafeBranchDeleted()
    {
        var handler = new StubHandler(
            Get(Pulls, Pr()),
            new(HttpMethod.Patch, Pulls, HttpStatusCode.OK, "{}", """{"state":"closed"}"""),
            Get(Repo, """{"default_branch":"main"}"""),
            Get(BaseQuery, "[]"),
            Get(HeadQuery + "1", "[]"),
            new(HttpMethod.Delete, Ref, HttpStatusCode.NoContent, ""));

        var result = await CleanAsync(handler);

        Assert.Equal("closed #7, deleted branch `feature/branch`.", result);
        handler.AssertComplete();
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, "")]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"message":"Reference does not exist"}""")]
    public async Task AlreadyClosedPullRequestAndMissingBranchAreSuccessful(HttpStatusCode status, string body)
    {
        var handler = SafeClosedBranch(new(HttpMethod.Delete, Ref, status, body));

        var result = await CleanAsync(handler);

        Assert.Equal("#7 was already closed, deleted branch `feature/branch`.", result);
        handler.AssertComplete();
    }

    [Fact]
    public async Task OtherUnprocessableDeleteIsAnError()
    {
        var handler = SafeClosedBranch(new(HttpMethod.Delete, Ref, HttpStatusCode.UnprocessableEntity, """{"message":"Validation failed"}"""));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CleanAsync(handler));

        Assert.Contains("status 422", error.Message);
        handler.AssertComplete();
    }

    [Fact]
    public async Task MergedPullRequestIsLeftAlone()
    {
        var handler = new StubHandler(Get(Pulls, Pr(merged: true)));

        Assert.Equal("#7 is merged and was left alone.", await CleanAsync(handler));
        handler.AssertComplete();
    }

    [Theory]
    [InlineData("", "o/r", "main", "its name is unknown")]
    [InlineData("feature/branch", "fork/r", "main", "it lives in a fork or the repository is gone")]
    [InlineData("feature/branch", "o/r", "feature/branch", "it is the base branch")]
    public async Task UnsafeHeadIsKeptWithoutBranchQueries(string head, string headRepo, string baseRef, string reason)
    {
        var handler = new StubHandler(Get(Pulls, Pr(state: "closed", head: head, headRepo: headRepo, baseRef: baseRef)));

        Assert.Equal($"#7 was already closed, kept branch `{head}` because {reason}.", await CleanAsync(handler));
        handler.AssertComplete();
    }

    [Fact]
    public async Task DefaultBranchIsKept()
    {
        var handler = new StubHandler(Get(Pulls, Pr(state: "closed")), Get(Repo, """{"default_branch":"feature/branch"}"""));

        Assert.Contains("because it is the default branch", await CleanAsync(handler));
        handler.AssertComplete();
    }

    [Fact]
    public async Task BranchWithDependantsIsKept()
    {
        var handler = new StubHandler(Get(Pulls, Pr(state: "closed")), Get(Repo, """{"default_branch":"main"}"""),
            Get(BaseQuery, """[{"number":8}]"""));

        Assert.Contains("because other open pull requests are based on it", await CleanAsync(handler));
        handler.AssertComplete();
    }

    [Fact]
    public async Task BranchUsedByAnotherPullRequestOnLaterPageIsKept()
    {
        var firstPage = "[" + string.Join(",", Enumerable.Repeat("""{"number":7}""", 100)) + "]";
        var handler = new StubHandler(Get(Pulls, Pr(state: "closed")), Get(Repo, """{"default_branch":"main"}"""),
            Get(BaseQuery, "[]"), Get(HeadQuery + "1", firstPage), Get(HeadQuery + "2", """[{"number":8}]"""));

        Assert.Contains("because another open pull request uses it", await CleanAsync(handler));
        handler.AssertComplete();
    }

    [Fact]
    public async Task CloseFailureStopsBeforeBranchOperations()
    {
        var handler = new StubHandler(Get(Pulls, Pr()),
            new(HttpMethod.Patch, Pulls, HttpStatusCode.Forbidden, "{}", """{"state":"closed"}"""));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CleanAsync(handler));

        Assert.Contains("status 403", error.Message);
        handler.AssertComplete();
    }

    [Fact]
    public async Task PullRequestLookupFailureStopsCleanup()
    {
        var handler = new StubHandler(new ExpectedRequest(HttpMethod.Get, Pulls, HttpStatusCode.NotFound, "{}"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CleanAsync(handler));

        Assert.Contains("status 404", error.Message);
        handler.AssertComplete();
    }

    [Fact]
    public async Task BranchSafetyQueryFailureStopsDeletion()
    {
        var handler = new StubHandler(Get(Pulls, Pr(state: "closed")), Get(Repo, """{"default_branch":"main"}"""),
            new(HttpMethod.Get, BaseQuery, HttpStatusCode.Forbidden, "{}"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CleanAsync(handler));

        Assert.Contains("status 403", error.Message);
        handler.AssertComplete();
    }

    private static StubHandler SafeClosedBranch(ExpectedRequest delete) => new(
        Get(Pulls, Pr(state: "closed")), Get(Repo, """{"default_branch":"main"}"""),
        Get(BaseQuery, "[]"), Get(HeadQuery + "1", """[{"number":7}]"""), delete);

    private static Task<string> CleanAsync(StubHandler handler) =>
        new GitHubPullRequestCleaner(handler).CloseAndDeleteBranchAsync("test-token", PullRequest, CancellationToken.None);

    private static string Pr(string state = "open", bool merged = false, string head = "feature/branch",
        string headRepo = "o/r", string baseRef = "main") =>
        JsonSerializer.Serialize(new
        {
            state,
            merged,
            head = new { @ref = head, repo = new { full_name = headRepo } },
            @base = new { @ref = baseRef, repo = new { full_name = "o/r" } }
        });

    private static ExpectedRequest Get(string path, string body) => new(HttpMethod.Get, path, HttpStatusCode.OK, body);

    private sealed record ExpectedRequest(HttpMethod Method, string Path, HttpStatusCode Status, string Body, string? RequestBody = null);

    private sealed class StubHandler(params ExpectedRequest[] expected) : HttpMessageHandler
    {
        private readonly Queue<ExpectedRequest> _expected = new(expected);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.NotEmpty(_expected);
            var next = _expected.Dequeue();
            Assert.Equal(next.Method, request.Method);
            Assert.Equal(next.Path, request.RequestUri!.PathAndQuery);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            Assert.Contains(request.Headers.Accept, value => value.MediaType == "application/vnd.github+json");
            Assert.NotEmpty(request.Headers.UserAgent);
            if (next.RequestBody is not null)
            {
                Assert.NotNull(request.Content);
                Assert.Equal(next.RequestBody, await request.Content.ReadAsStringAsync(cancellationToken));
            }
            else
            {
                Assert.Null(request.Content);
            }

            return new HttpResponseMessage(next.Status) { Content = new StringContent(next.Body) };
        }

        public void AssertComplete() => Assert.Empty(_expected);
    }
}
