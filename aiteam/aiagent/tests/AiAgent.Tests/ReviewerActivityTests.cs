using System.Net;
using System.Text;
using AiAgent.Capabilities.Review;
using AiAgent.Core;
using AiAgent.Repositories;
using AiTeam.Rules;

namespace AiAgent.Tests;

public sealed class ReviewerActivityTests
{
    private const string Reviewer = "copilot-pull-request-reviewer";

    [Fact]
    public async Task NoActivityIsFalse() =>
        Assert.False(await Run(new Stub()));

    [Fact]
    public async Task EmptyCommentedReviewCounts() =>
        Assert.True(await Run(new Stub(reviews: Items(Reviewer, 1))));

    [Fact]
    public async Task IssueCommentCounts() =>
        Assert.True(await Run(new Stub(issueComments: Items(Reviewer, 1))));

    [Fact]
    public async Task InlineReviewCommentCounts() =>
        Assert.True(await Run(new Stub(reviewComments: Items(Reviewer, 1))));

    [Fact]
    public async Task OtherUsersDoNotCount() =>
        Assert.False(await Run(new Stub(Items("someone", 1), Items("aiAgent", 1), Items("other", 1))));

    [Fact]
    public async Task BotSuffixAndCaseMatch() =>
        Assert.True(await Run(new Stub(reviews: Items("Copilot-Pull-Request-Reviewer[bot]", 1))));

    [Fact]
    public async Task FindsMatchOnSecondPage()
    {
        var stub = new Stub(reviews: Items("someone", ReviewGitHubClient.PageSize), reviewsPage2: Items(Reviewer, 1));
        Assert.True(await Run(stub));
    }

    [Fact]
    public void TrackedIssueCopiesStepEnteredAt()
    {
        var entered = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var task = new WorkTask(1, "DFAI-1", "DFAI", "t", "d", "todo", "Task", null, 0, null, null, null, entered, entered)
        {
            StepEnteredAt = entered
        };
        Assert.Equal(entered, TrackedIssue.From(task).StepEnteredAt);
    }

    private static string Items(string login, int count) =>
        "[" + string.Join(",", Enumerable.Repeat($$$"""{"id":1,"body":"","state":"COMMENTED","user":{"login":"{{{login}}}"}}""", count)) + "]";

    private static async Task<bool> Run(Stub stub)
    {
        using var client = new ReviewGitHubClient("t", Reviewer, 3, new NoStore(), stub);
        return await client.HasReviewerActivityAsync(
            new(5, new AgentPullRequestRecord(1, "DFAI-1", "https://github.com/o/r", 7, "https://github.com/o/r/pull/7")),
            CancellationToken.None);
    }

    private sealed class NoStore : IReviewAttemptStore
    {
        public IReadOnlyDictionary<long, string> GetHandledComments(long pullRequestId, int maxAttempts) => new Dictionary<long, string>();
        public IReadOnlyDictionary<long, int> GetAttempts(long pullRequestId, IReadOnlyCollection<long> commentIds) => new Dictionary<long, int>();
        public void Record(long agentId, long pullRequestId, IReadOnlyCollection<long> commentIds, string status, bool countAttempt, string? error) { }
    }

    private sealed class Stub(
        string reviews = "[]", string issueComments = "[]", string reviewComments = "[]", string reviewsPage2 = "[]")
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var page2 = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal);
            var json = path switch
            {
                "/repos/o/r/pulls/7/reviews" => page2 ? reviewsPage2 : reviews,
                "/repos/o/r/issues/7/comments" => page2 ? "[]" : issueComments,
                "/repos/o/r/pulls/7/comments" => page2 ? "[]" : reviewComments,
                _ => throw new InvalidOperationException($"Unexpected request: {path}")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
