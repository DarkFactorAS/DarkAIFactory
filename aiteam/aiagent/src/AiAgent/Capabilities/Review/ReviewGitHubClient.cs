using System.Globalization;
using AiAgent.Repositories;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiAgent.Capabilities.Review;

/// <summary>
/// Reads inline review comments through the GitHub GraphQL API (the REST API does not expose
/// resolved state). Threads are paged with cursors.
/// </summary>
public sealed class ReviewGitHubClient : IReviewThreadResolver, IMergeRequestGitHub, IDisposable
{
    public const int PageSize = 100;

    /// <summary>GitHub's pull-request files endpoint returns at most this many files.</summary>
    public const int MaxListedFiles = 3000;

    /// <summary>The compare endpoint returns at most this many files; a full list may be truncated.</summary>
    private const int MaxCompareFiles = 300;

    private const string PullRequestQuery =
        """
        query($owner: String!, $name: String!, $number: Int!, $cursor: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              state
              headRefName
              baseRefName
              headRefOid
              reviewThreads(first: 100, after: $cursor) {
                pageInfo { hasNextPage endCursor }
                nodes {
                  id
                  line
                  isResolved
                  isOutdated
                  comments(first: 100) {
                    pageInfo { hasNextPage endCursor }
                    nodes { fullDatabaseId body path author { login } }
                  }
                }
              }
            }
          }
        }
        """;
    private const string PullRequestMetadataQuery =
        """
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              state
              headRefName
              baseRefName
              headRefOid
            }
          }
        }
        """;
    private const string ThreadCommentsQuery =
        """
        query($threadId: ID!, $cursor: String) {
          node(id: $threadId) {
            ... on PullRequestReviewThread {
              line
              comments(first: 100, after: $cursor) {
                pageInfo { hasNextPage endCursor }
                nodes { fullDatabaseId body path author { login } }
              }
            }
          }
        }
        """;
    private const string MergeQueueQuery =
        """
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              id
              state
              isMergeQueueEnabled
              isInMergeQueue
              mergeQueueEntry { state }
              timelineItems(last: 10, itemTypes: [ADDED_TO_MERGE_QUEUE_EVENT, REMOVED_FROM_MERGE_QUEUE_EVENT]) {
                nodes {
                  __typename
                  ... on RemovedFromMergeQueueEvent { reason }
                }
              }
            }
          }
        }
        """;
    private const string EnqueueMutation =
        "mutation($pullRequestId: ID!, $expectedHeadOid: GitObjectID!) { enqueuePullRequest(input: {pullRequestId: $pullRequestId, expectedHeadOid: $expectedHeadOid}) { mergeQueueEntry { id } } }";
    private const string ResolveThreadMutation =
        "mutation($threadId: ID!) { resolveReviewThread(input: {threadId: $threadId}) { thread { id isResolved } } }";
    private const string ReplyToThreadMutation =
        "mutation($threadId: ID!, $body: String!) { addPullRequestReviewThreadReply(input: {pullRequestReviewThreadId: $threadId, body: $body}) { comment { id } } }";

    private readonly HttpClient _httpClient;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Found, DateTimeOffset CheckedAt)> _closerLookCache = new();
    private readonly IReviewAttemptStore _attempts;
    private readonly string _reviewerLogin;
    private readonly int _maxAttempts;

    public ReviewGitHubClient(
        string token,
        string reviewerLogin,
        int maxAttempts,
        IReviewAttemptStore attempts,
        HttpMessageHandler? handler = null,
        Uri? apiUrl = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.BaseAddress = apiUrl ?? new Uri("https://api.github.com/");
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiAgent/1.0");
        _reviewerLogin = reviewerLogin;
        _maxAttempts = maxAttempts;
        _attempts = attempts;
    }

    /// <summary>The given agent pull requests that are still open on GitHub.</summary>
    public async Task<IReadOnlyList<StoredAgentPullRequest>> ListOpenPullRequestsAsync(
        IEnumerable<StoredAgentPullRequest> pullRequests, CancellationToken cancellationToken)
    {
        var open = new List<StoredAgentPullRequest>();
        foreach (var pullRequest in pullRequests)
        {
            var page = await FetchThreadsPageAsync(pullRequest, null, cancellationToken, metadataOnly: true);
            if (string.Equals(page.State, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                open.Add(pullRequest);
            }
        }

        return open;
    }

    /// <summary>GitHub state (OPEN, MERGED, CLOSED) of each given pull request, keyed by stored id.</summary>
    public async Task<IReadOnlyDictionary<long, string>> ListPullRequestStatesAsync(
        IEnumerable<StoredAgentPullRequest> pullRequests, CancellationToken cancellationToken)
    {
        var states = new Dictionary<long, string>();
        foreach (var pullRequest in pullRequests)
        {
            var page = await FetchThreadsPageAsync(pullRequest, null, cancellationToken, metadataOnly: true);
            states[pullRequest.Id] = page.State;
        }

        return states;
    }

    /// <summary>
    /// Hands the pull request to the merge queue, pinned to the expected head commit so it fails if commits were
    /// pushed since the check. Branch protection is never bypassed.
    /// </summary>
    public async Task EnqueueAsync(
        StoredAgentPullRequest pullRequest, string nodeId, string headSha, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["query"] = EnqueueMutation,
            ["variables"] = new JsonObject { ["pullRequestId"] = nodeId, ["expectedHeadOid"] = headSha }
        };
        await SendGraphQlAsync(body, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
    }

    private async Task<MergeQueueFacts> GetMergeQueueFactsAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var segments = new Uri(pullRequest.PullRequest.RepositoryUrl).AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 2)
        {
            throw new InvalidDataException($"Cannot read owner and repository from \"{pullRequest.PullRequest.RepositoryUrl}\".");
        }

        var name = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        var body = new JsonObject
        {
            ["query"] = MergeQueueQuery,
            ["variables"] = new JsonObject
            {
                ["owner"] = segments[0],
                ["name"] = name,
                ["number"] = pullRequest.PullRequest.PullRequestNumber
            }
        };
        var root = await SendGraphQlAsync(body, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
        var node = root["data"]?["repository"]?["pullRequest"]
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var events = node["timelineItems"]?["nodes"]?.AsArray() ?? [];
        var last = events.Count > 0 ? events[^1] : null;
        var removed = string.Equals(last?["__typename"]?.GetValue<string>(), "RemovedFromMergeQueueEvent", StringComparison.Ordinal);
        return new MergeQueueFacts(
            node["id"]?.GetValue<string>() ?? string.Empty,
            node["isMergeQueueEnabled"]?.GetValue<bool>() ?? false,
            (node["isInMergeQueue"]?.GetValue<bool>() ?? false) || node["mergeQueueEntry"] is JsonObject,
            removed,
            removed ? last?["reason"]?.GetValue<string>() : null);
    }

    private sealed record MergeQueueFacts(
        string NodeId, bool Required, bool InQueue, bool Dequeued, string? DequeueReason);

    /// <summary>Head branch name, base branch name and head commit of the pull request.</summary>
    public async Task<(string Branch, string BaseBranch, string Sha)> GetBranchesAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var page = await FetchThreadsPageAsync(pullRequest, null, cancellationToken, metadataOnly: true);
        return (page.HeadBranch, page.BaseBranch, page.HeadSha);
    }

    /// <summary>Head branch name and commit of the pull request.</summary>
    public async Task<(string Branch, string Sha)> GetHeadAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var page = await FetchThreadsPageAsync(pullRequest, null, cancellationToken, metadataOnly: true);
        return (page.HeadBranch, page.HeadSha);
    }

    /// <summary>
    /// Comments by the reviewer that are not resolved, not outdated and not already handled.
    /// Returns nothing when the pull request is not open.
    /// </summary>
    public async Task<IReadOnlyList<ReviewComment>> GetActionableCommentsAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken) =>
        (await ScanCommentsAsync(pullRequest, cancellationToken)).Actionable;

    /// <summary>
    /// Actionable comments plus counts of the other unresolved, current comments, for diagnostics.
    /// Returns an empty scan when the pull request is not open.
    /// </summary>
    public async Task<ReviewCommentScan> ScanCommentsAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var handled = _attempts.GetHandledComments(pullRequest.Id, _maxAttempts);
        var result = new List<ReviewComment>();
        var threadMembers = new List<ReviewThreadMember>();
        var otherAuthors = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var openComments = 0;
        var handledComments = 0;
        var failedComments = 0;
        string? cursor = null;
        while (true)
        {
            var page = await FetchThreadsPageAsync(pullRequest, cursor, cancellationToken);
            if (!string.Equals(page.State, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                return ReviewCommentScan.Empty;
            }

            foreach (var thread in page.Threads)
            {
                if (thread.IsResolved || thread.IsOutdated)
                {
                    continue;
                }

                AddActionableComments(thread.Comments, page.HeadSha, thread.Id);
                var hasNextCommentPage = thread.HasNextCommentPage;
                var commentCursor = thread.CommentEndCursor;
                while (hasNextCommentPage)
                {
                    if (string.IsNullOrEmpty(thread.Id) || commentCursor is null)
                    {
                        throw new InvalidDataException("GitHub returned an incomplete review-thread comment page.");
                    }

                    var commentPage = await FetchThreadCommentsPageAsync(
                        pullRequest, thread.Id, commentCursor, cancellationToken);
                    AddActionableComments(commentPage.Comments, page.HeadSha, thread.Id);
                    hasNextCommentPage = commentPage.HasNextPage;
                    commentCursor = commentPage.EndCursor;
                }
            }

            if (!page.HasNextPage || page.EndCursor is null)
            {
                return new ReviewCommentScan(result, openComments, handledComments, failedComments, otherAuthors)
                {
                    ThreadMembers = threadMembers
                };
            }

            cursor = page.EndCursor;
        }

        void AddActionableComments(IEnumerable<CommentInfo> comments, string headSha, string threadId)
        {
            foreach (var comment in comments)
            {
                openComments++;
                var status = "Actionable";
                if (!string.Equals(comment.Author, _reviewerLogin, StringComparison.OrdinalIgnoreCase))
                {
                    var author = string.IsNullOrEmpty(comment.Author) ? "(unknown)" : comment.Author;
                    otherAuthors[author] = otherAuthors.GetValueOrDefault(author) + 1;
                    status = "OtherAuthor";
                }
                else if (handled.TryGetValue(comment.Id, out var handledStatus))
                {
                    if (string.Equals(handledStatus, "Resolved", StringComparison.OrdinalIgnoreCase))
                    {
                        handledComments++;
                        status = "Resolved";
                    }
                    else
                    {
                        failedComments++;
                        status = "Failed";
                    }
                }
                else
                {
                    result.Add(new ReviewComment(
                        comment.Id, pullRequest.Id, pullRequest.PullRequest.PullRequestNumber, comment.Path, comment.Line,
                        comment.Body, comment.Author, headSha, threadId));
                }

                threadMembers.Add(new ReviewThreadMember(comment.Id, threadId, status));
            }
        }
    }

    /// <summary>Resolves a review thread on GitHub (needs a token allowed to resolve conversations).</summary>
    public async Task ResolveThreadAsync(
        StoredAgentPullRequest pullRequest, string threadId, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["query"] = ResolveThreadMutation,
            ["variables"] = new JsonObject { ["threadId"] = threadId }
        };
        await SendGraphQlAsync(body, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
    }

    /// <summary>Posts a reply in a review thread (needs Pull requests: write).</summary>
    public async Task ReplyToThreadAsync(
        StoredAgentPullRequest pullRequest, string threadId, string body, CancellationToken cancellationToken)
    {
        var request = new JsonObject
        {
            ["query"] = ReplyToThreadMutation,
            ["variables"] = new JsonObject { ["threadId"] = threadId, ["body"] = body }
        };
        await SendGraphQlAsync(request, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
    }

    /// <summary>
    /// Counts every unresolved review thread, including outdated ones: readiness to merge must not ignore
    /// outdated threads even though they are not actionable for automatic fixes. Returns null when the pull
    /// request is no longer open, since a closed or merged pull request must never be reported as ready.
    /// </summary>
    public async Task<int?> CountUnresolvedThreadsAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var unresolved = 0;
        string? cursor = null;
        while (true)
        {
            var page = await FetchThreadsPageAsync(pullRequest, cursor, cancellationToken);
            if (!string.Equals(page.State, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            unresolved += page.Threads.Count(thread => !thread.IsResolved);
            if (!page.HasNextPage || page.EndCursor is null)
            {
                return unresolved;
            }

            cursor = page.EndCursor;
        }
    }

    /// <summary>Total and unresolved review threads; null when the pull request is no longer open.</summary>
    public async Task<(int Total, int Unresolved)?> CountThreadsAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        int total = 0, unresolved = 0;
        string? cursor = null;
        while (true)
        {
            var page = await FetchThreadsPageAsync(pullRequest, cursor, cancellationToken);
            if (!string.Equals(page.State, "OPEN", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            total += page.Threads.Count;
            unresolved += page.Threads.Count(thread => !thread.IsResolved);
            if (!page.HasNextPage || page.EndCursor is null)
            {
                return (total, unresolved);
            }

            cursor = page.EndCursor;
        }
    }

    /// <summary>Draft flag, mergeable state, head and every changed file of the pull request (REST).</summary>
    public async Task<PullRequestMergeInfo> GetMergeInfoAsync(
        StoredAgentPullRequest pullRequest, string approvalPhrase, CancellationToken cancellationToken)
    {
        var path = RestPath(pullRequest);
        var node = await SendRestAsync(HttpMethod.Get, path, null, cancellationToken)
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} not found.");

        // The files endpoint lists at most MaxListedFiles files, so a larger pull request cannot be fully
        // checked; fail closed instead of evaluating a truncated file list.
        var changedFiles = node["changed_files"]?.GetValue<int>()
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} does not report changed_files.");
        if (changedFiles > MaxListedFiles)
        {
            throw new InvalidDataException(
                $"Pull request {pullRequest.PullRequest.PullRequestUrl} changes {changedFiles} files; GitHub lists at most {MaxListedFiles}, so not every changed file can be checked.");
        }

        var files = new List<string>();
        for (var page = 1; ; page++)
        {
            var list = (await SendRestAsync(HttpMethod.Get, $"{path}/files?per_page={PageSize}&page={page}", null, cancellationToken))
                ?.AsArray() ?? [];
            foreach (var file in list)
            {
                files.Add(file?["filename"]?.GetValue<string>() ?? string.Empty);
                if (file?["previous_filename"]?.GetValue<string>() is { Length: > 0 } previous)
                {
                    files.Add(previous);
                }
            }

            if (list.Count < PageSize)
            {
                break;
            }
        }

        var headSha = node["head"]?["sha"]?.GetValue<string>() ?? string.Empty;
        var baseBranch = node["base"]?["ref"]?.GetValue<string>() ?? string.Empty;
        var repoPath = path[..path.IndexOf("/pulls/", StringComparison.Ordinal)];
        var headRef = node["head"]?["ref"]?.GetValue<string>() ?? string.Empty;

        var compare = await SendRestAsync(
            HttpMethod.Get,
            $"{repoPath}/compare/{Uri.EscapeDataString(baseBranch)}...{Uri.EscapeDataString(headSha)}", null, cancellationToken);
        var behindBy = compare?["behind_by"]?.GetValue<int>() ?? 0;

        var checks = await GetChecksProblemAsync(repoPath, headSha, cancellationToken);
        var queue = await GetMergeQueueFactsAsync(pullRequest, cancellationToken);
        return new PullRequestMergeInfo(
            node["draft"]?.GetValue<bool>() ?? false,
            node["mergeable_state"]?.GetValue<string>() ?? "unknown",
            headSha,
            headRef,
            files)
        {
            BaseBranch = baseBranch,
            BehindBy = behindBy,
            ChecksProblem = checks.Problem,
            ChecksPending = checks.Pending,
            MergeQueueRequired = queue.Required,
            InMergeQueue = queue.InQueue,
            NodeId = queue.NodeId,
            DequeuedAfterLastEnqueue = queue.Dequeued,
            DequeueReason = queue.DequeueReason,
            ReviewerApproved = await HasReviewerApprovalAsync(path, repoPath, baseBranch, headSha, approvalPhrase, cancellationToken)
        };
    }

    /// <summary>
    /// True when the reviewer's approval phrase applies to the current head of the pull request. Cheaper than
    /// <see cref="GetMergeInfoAsync"/>: it does not load files, checks or the compare data.
    /// </summary>
    public async Task<bool> HasReviewerApprovalAsync(
        StoredAgentPullRequest pullRequest, string approvalPhrase, CancellationToken cancellationToken)
    {
        var path = RestPath(pullRequest);
        var node = await SendRestAsync(HttpMethod.Get, path, null, cancellationToken)
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var headSha = node["head"]?["sha"]?.GetValue<string>() ?? string.Empty;
        var baseBranch = node["base"]?["ref"]?.GetValue<string>() ?? string.Empty;
        var repoPath = path[..path.IndexOf("/pulls/", StringComparison.Ordinal)];
        return await HasReviewerApprovalAsync(path, repoPath, baseBranch, headSha, approvalPhrase, cancellationToken);
    }

    /// <summary>Asks GitHub to merge the base branch into the head branch (no force push), pinned to the head.</summary>
    public async Task UpdateBranchAsync(
        StoredAgentPullRequest pullRequest, string headSha, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["expected_head_sha"] = headSha };
        await SendRestAsync(HttpMethod.Put, $"{RestPath(pullRequest)}/update-branch", body, cancellationToken);
    }

    /// <summary>
    /// Null when every check run is completed with success, skipped or neutral and the combined commit status is
    /// not failing or pending; otherwise a description.
    /// </summary>
    private async Task<(string? Problem, bool Pending)> GetChecksProblemAsync(string repoPath, string headSha, CancellationToken cancellationToken)
    {
        var runs = await SendRestAsync(HttpMethod.Get, $"{repoPath}/commits/{headSha}/check-runs?per_page={PageSize}", null, cancellationToken);
        var total = runs?["total_count"]?.GetValue<int>() ?? 0;
        var list = runs?["check_runs"]?.AsArray() ?? [];
        if (total > list.Count)
        {
            return ("too many check runs to verify", false);
        }

        foreach (var run in list)
        {
            var name = run?["name"]?.GetValue<string>() ?? "check";
            if (!string.Equals(run?["status"]?.GetValue<string>(), "completed", StringComparison.OrdinalIgnoreCase))
            {
                return ($"check '{name}' is not finished", true);
            }

            var conclusion = run?["conclusion"]?.GetValue<string>() ?? string.Empty;
            if (conclusion is not ("success" or "skipped" or "neutral"))
            {
                return ($"check '{name}' concluded '{conclusion}'", false);
            }
        }

        var status = await SendRestAsync(HttpMethod.Get, $"{repoPath}/commits/{headSha}/status", null, cancellationToken);
        var state = status?["state"]?.GetValue<string>() ?? "success";
        var statusCount = status?["total_count"]?.GetValue<int>() ?? 0;
        return statusCount > 0 && !string.Equals(state, "success", StringComparison.OrdinalIgnoreCase)
            ? ($"commit status is '{state}'", string.Equals(state, "pending", StringComparison.OrdinalIgnoreCase))
            : (null, false);
    }

    /// <summary>
    /// Why the head of the pull request is red, as far as GitHub tells: every failed check run with its annotations,
    /// output summary and (for GitHub Actions jobs) the end of its log, plus failing commit statuses. A code failure
    /// is checked against the base branch so a build that was already red there is not blamed on the pull request.
    /// Logs and annotations are best effort: a token without Actions read access still gets the check names.
    /// </summary>
    public async Task<CiFailureReport> GetCiFailureReportAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var path = RestPath(pullRequest);
        var node = await SendRestAsync(HttpMethod.Get, path, null, cancellationToken)
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var headSha = node["head"]?["sha"]?.GetValue<string>() ?? string.Empty;
        var headRef = node["head"]?["ref"]?.GetValue<string>() ?? string.Empty;
        var baseBranch = node["base"]?["ref"]?.GetValue<string>() ?? string.Empty;
        var repoPath = path[..path.IndexOf("/pulls/", StringComparison.Ordinal)];

        var runs = await ListCheckRunsAsync(repoPath, Uri.EscapeDataString(headSha), null, cancellationToken);
        var pending = runs.Any(run =>
            !string.Equals(run["status"]?.GetValue<string>(), "completed", StringComparison.OrdinalIgnoreCase));
        var status = await SendRestAsync(HttpMethod.Get, $"{repoPath}/commits/{headSha}/status", null, cancellationToken);
        pending |= (status?["total_count"]?.GetValue<int>() ?? 0) > 0
            && string.Equals(status?["state"]?.GetValue<string>(), "pending", StringComparison.OrdinalIgnoreCase);
        if (pending)
        {
            return new CiFailureReport(headSha, headRef, baseBranch, true, [], []);
        }

        var failed = new List<CiFailedCheck>();
        foreach (var run in runs.Where(run => CiFailurePolicy.IsFailure(run["conclusion"]?.GetValue<string>())))
        {
            var id = run["id"]?.GetValue<long>() ?? 0;
            var name = run["name"]?.GetValue<string>() ?? "check";
            var conclusion = run["conclusion"]?.GetValue<string>() ?? string.Empty;
            var kind = CiFailurePolicy.Classify(conclusion);
            var isActions = string.Equals(run["app"]?["slug"]?.GetValue<string>(), "github-actions", StringComparison.OrdinalIgnoreCase);
            var output = run["output"];
            var summary = string.Join("\n", new[]
                {
                    output?["title"]?.GetValue<string>(), output?["summary"]?.GetValue<string>()
                }.Where(text => !string.IsNullOrWhiteSpace(text)));
            IReadOnlyList<CiAnnotation> annotations = [];
            var log = string.Empty;
            var failsOnBase = false;
            if (kind == CiFailureKind.Code && id > 0)
            {
                annotations = await TryGetAnnotationsAsync(repoPath, id, cancellationToken);
                log = isActions ? await TryGetJobLogExcerptAsync(repoPath, id, cancellationToken) : string.Empty;
                failsOnBase = await FailsOnBaseAsync(repoPath, baseBranch, name, cancellationToken);
            }

            failed.Add(new CiFailedCheck(id, name, conclusion, kind, annotations, summary, log)
            {
                IsActionsJob = isActions,
                FailsOnBase = failsOnBase
            });
        }

        foreach (var commitStatus in status?["statuses"]?.AsArray() ?? [])
        {
            var state = commitStatus?["state"]?.GetValue<string>();
            if (state is "failure" or "error")
            {
                failed.Add(new CiFailedCheck(
                    0, commitStatus?["context"]?.GetValue<string>() ?? "status", state, CiFailureKind.External, [],
                    commitStatus?["description"]?.GetValue<string>() ?? string.Empty, string.Empty));
            }
        }

        var changedFiles = failed.Count == 0 ? [] : await ListChangedFilesAsync(path, cancellationToken);
        return new CiFailureReport(headSha, headRef, baseBranch, false, failed, changedFiles);
    }

    /// <summary>
    /// Re-runs the failed jobs of the workflow run that holds this Actions job, but only on its first attempt, so a
    /// failure is re-run at most once. Returns false when it was already re-run or the run cannot be found.
    /// </summary>
    public async Task<bool> TryRerunFailedJobsAsync(
        StoredAgentPullRequest pullRequest, long jobId, CancellationToken cancellationToken)
    {
        var repoPath = RepoPath(pullRequest);
        var job = await SendRestAsync(HttpMethod.Get, $"{repoPath}/actions/jobs/{jobId}", null, cancellationToken);
        var runId = job?["run_id"]?.GetValue<long>();
        var attempt = job?["run_attempt"]?.GetValue<int>() ?? 1;
        if (runId is null || attempt > 1)
        {
            return false;
        }

        await SendRestAsync(HttpMethod.Post, $"{repoPath}/actions/runs/{runId}/rerun-failed-jobs", new JsonObject(), cancellationToken);
        return true;
    }

    /// <summary>True when an issue comment on the pull request contains <paramref name="marker"/>.</summary>
    public async Task<bool> HasPullRequestCommentAsync(
        StoredAgentPullRequest pullRequest, string marker, CancellationToken cancellationToken)
    {
        var commentsPath = RestPath(pullRequest).Replace("/pulls/", "/issues/", StringComparison.Ordinal) + "/comments";
        for (var page = 1; ; page++)
        {
            var list = (await SendRestAsync(HttpMethod.Get, $"{commentsPath}?per_page={PageSize}&page={page}", null, cancellationToken))
                ?.AsArray() ?? [];
            if (list.Any(item => item?["body"]?.GetValue<string>()?.Contains(marker, StringComparison.Ordinal) == true))
            {
                return true;
            }

            if (list.Count < PageSize)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// True when the configured reviewer has left anything on the pull request: a review in any state, a
    /// conversation comment or an inline review comment. Stops paging at the first match; errors propagate.
    /// </summary>
    public async Task<bool> HasReviewerActivityAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var pullPath = RestPath(pullRequest);
        var reviewer = NormalizeBotLogin(_reviewerLogin);
        var paths = new[]
        {
            $"{pullPath}/reviews",
            pullPath.Replace("/pulls/", "/issues/", StringComparison.Ordinal) + "/comments",
            $"{pullPath}/comments"
        };

        foreach (var path in paths)
        {
            for (var page = 1; ; page++)
            {
                var list = (await SendRestAsync(HttpMethod.Get, $"{path}?per_page={PageSize}&page={page}", null, cancellationToken))
                    ?.AsArray() ?? [];
                if (list.Any(item => string.Equals(
                        NormalizeBotLogin(item?["user"]?["login"]?.GetValue<string>()), reviewer,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                if (list.Count < PageSize)
                {
                    break;
                }
            }
        }

        return false;
    }

    /// <summary>Posts a conversation comment on the pull request.</summary>
    public async Task PostPullRequestCommentAsync(
        StoredAgentPullRequest pullRequest, string body, CancellationToken cancellationToken)
    {
        var commentsPath = RestPath(pullRequest).Replace("/pulls/", "/issues/", StringComparison.Ordinal) + "/comments";
        await SendRestAsync(HttpMethod.Post, commentsPath, new JsonObject { ["body"] = body }, cancellationToken);
    }

    private async Task<List<JsonNode>> ListCheckRunsAsync(
        string repoPath, string reference, string? checkName, CancellationToken cancellationToken)
    {
        var runs = new List<JsonNode>();
        var filter = checkName is null ? string.Empty : $"&check_name={Uri.EscapeDataString(checkName)}";
        for (var page = 1; page <= 5; page++)
        {
            var result = await SendRestAsync(
                HttpMethod.Get, $"{repoPath}/commits/{reference}/check-runs?per_page={PageSize}&page={page}{filter}", null,
                cancellationToken);
            var list = result?["check_runs"]?.AsArray() ?? [];
            runs.AddRange(list.Where(item => item is not null)!);
            if (list.Count < PageSize)
            {
                break;
            }
        }

        return runs;
    }

    private async Task<bool> FailsOnBaseAsync(
        string repoPath, string baseBranch, string checkName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(baseBranch))
        {
            return false;
        }

        try
        {
            var runs = await ListCheckRunsAsync(repoPath, Uri.EscapeDataString(baseBranch), checkName, cancellationToken);
            return runs.Any(run =>
                string.Equals(run["status"]?.GetValue<string>(), "completed", StringComparison.OrdinalIgnoreCase)
                && CiFailurePolicy.Classify(run["conclusion"]?.GetValue<string>()) == CiFailureKind.Code
                && CiFailurePolicy.IsFailure(run["conclusion"]?.GetValue<string>()));
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<CiAnnotation>> TryGetAnnotationsAsync(
        string repoPath, long checkRunId, CancellationToken cancellationToken)
    {
        try
        {
            var list = (await SendRestAsync(
                    HttpMethod.Get, $"{repoPath}/check-runs/{checkRunId}/annotations?per_page={PageSize}", null, cancellationToken))
                ?.AsArray() ?? [];
            return list
                .Where(item => item?["annotation_level"]?.GetValue<string>() is "failure" or "warning")
                .OrderBy(item => item?["annotation_level"]?.GetValue<string>() == "failure" ? 0 : 1)
                .Select(item => new CiAnnotation(
                    item?["path"]?.GetValue<string>() ?? string.Empty,
                    item?["start_line"]?.GetValue<int>(),
                    item?["annotation_level"]?.GetValue<string>() ?? string.Empty,
                    item?["message"]?.GetValue<string>() ?? string.Empty))
                .Take(CiFailurePolicy.MaxAnnotationsPerCheck)
                .ToList();
        }
        catch (HttpRequestException)
        {
            return [];
        }
    }

    private async Task<string> TryGetJobLogExcerptAsync(string repoPath, long jobId, CancellationToken cancellationToken)
    {
        try
        {
            // GitHub answers with a redirect to a short-lived download URL; HttpClient follows it and drops the
            // Authorization header on the way.
            using var response = await _httpClient.GetAsync($"{repoPath}/actions/jobs/{jobId}/logs", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return string.Empty;
            }

            return CiFailurePolicy.LogExcerpt(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (HttpRequestException)
        {
            return string.Empty;
        }
    }

    private async Task<IReadOnlyList<string>> ListChangedFilesAsync(string pullPath, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        for (var page = 1; page <= MaxListedFiles / PageSize; page++)
        {
            var list = (await SendRestAsync(HttpMethod.Get, $"{pullPath}/files?per_page={PageSize}&page={page}", null, cancellationToken))
                ?.AsArray() ?? [];
            files.AddRange(list
                .Where(file => file?["status"]?.GetValue<string>() != "removed")
                .Select(file => file?["filename"]?.GetValue<string>() ?? string.Empty)
                .Where(file => file.Length > 0));
            if (list.Count < PageSize)
            {
                break;
            }
        }

        return files;
    }

    private static string RepoPath(StoredAgentPullRequest pullRequest)
    {
        var path = RestPath(pullRequest);
        return path[..path.IndexOf("/pulls/", StringComparison.Ordinal)];
    }

    /// <summary>
    /// REST endpoints report GitHub App logins with a "[bot]" suffix (for example
    /// "copilot-pull-request-reviewer[bot]") while GraphQL omits it, so strip the suffix before comparing.
    /// </summary>
    private static string? NormalizeBotLogin(string? login)
    {
        const string botSuffix = "[bot]";
        return login is not null && login.EndsWith(botSuffix, StringComparison.OrdinalIgnoreCase)
            ? login[..^botSuffix.Length]
            : login;
    }

    /// <summary>
    /// True when a submitted review by the reviewer contains the approval phrase and was made on the latest commit
    /// that is not a verified base-only merge, or on a later commit. Conversation comments never count: GitHub does
    /// not bind them to a head commit, and commit timestamps are author-controlled, so a commit created before the
    /// comment but pushed afterwards could otherwise pass unreviewed. A merge commit preserves an earlier
    /// approval only when its second parent is on the base branch and every file in it matches one of its parents,
    /// so feature merges and merges with manual edits or conflict resolutions invalidate the approval.
    /// Fails closed (false) when the retrieved commit history does not end at <paramref name="headSha"/>, for
    /// example because GitHub caps the pull request commit list at 250 entries.
    /// </summary>
    private async Task<bool> HasReviewerApprovalAsync(
        string pullPath, string repoPath, string baseBranch, string headSha, string phrase, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(phrase) || string.IsNullOrWhiteSpace(headSha))
        {
            return false;
        }

        var commits = new List<JsonNode>();
        for (var page = 1; page <= 3; page++)
        {
            var list = (await SendRestAsync(HttpMethod.Get, $"{pullPath}/commits?per_page={PageSize}&page={page}", null, cancellationToken))
                ?.AsArray() ?? [];
            commits.AddRange(list.Where(item => item is not null)!);
            if (list.Count < PageSize)
            {
                break;
            }
        }

        if (commits.Count == 0
            || !string.Equals(commits[^1]["sha"]?.GetValue<string>(), headSha, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var lastIndex = 0;
        for (var index = commits.Count - 1; index >= 0; index--)
        {
            if (!await IsVerifiedBaseOnlyMergeAsync(repoPath, baseBranch, commits[index], cancellationToken))
            {
                lastIndex = index;
                break;
            }
        }

        var shas = commits.Select(commit => commit["sha"]?.GetValue<string>() ?? string.Empty).ToList();

        bool IsReviewer(JsonNode? item) =>
            string.Equals(
                NormalizeBotLogin(item?["user"]?["login"]?.GetValue<string>()),
                NormalizeBotLogin(_reviewerLogin),
                StringComparison.OrdinalIgnoreCase);

        // Read every page of reviews so a qualifying approval beyond the first page is not missed.
        var reviews = new List<JsonNode?>();
        for (var page = 1; ; page++)
        {
            var list = (await SendRestAsync(HttpMethod.Get, $"{pullPath}/reviews?per_page={PageSize}&page={page}", null, cancellationToken))
                ?.AsArray() ?? [];
            reviews.AddRange(list);
            if (list.Count < PageSize)
            {
                break;
            }
        }

        // Only the newest submitted review by the reviewer on the latest non-merge commit (or later) decides: a
        // later review without the phrase, such as CHANGES_REQUESTED, withdraws an earlier approval. Pending reviews
        // are not submitted and are skipped. The decisive review must be APPROVED or COMMENTED and contain the
        // phrase; dismissed reviews keep their body and commit ID but must never enable a merge.
        var latest = reviews
            .Where(IsReviewer)
            .Where(review => !string.Equals(review?["state"]?.GetValue<string>(), "PENDING", StringComparison.OrdinalIgnoreCase))
            .Where(review => shas.IndexOf(review?["commit_id"]?.GetValue<string>() ?? string.Empty) >= lastIndex)
            .LastOrDefault();
        if (latest is null)
        {
            return false;
        }

        var state = latest["state"]?.GetValue<string>();
        return (string.Equals(state, "APPROVED", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "COMMENTED", StringComparison.OrdinalIgnoreCase))
            && (latest["body"]?.GetValue<string>() ?? string.Empty).Contains(phrase, StringComparison.Ordinal);
    }

    /// <summary>
    /// True only when <paramref name="commit"/> is a two-parent merge whose second parent is on the base branch and
    /// whose content adds nothing of its own: every file differs from at most one parent, so it equals either the
    /// previous head or the base version. Fails closed on truncated comparisons or GitHub errors.
    /// </summary>
    private async Task<bool> IsVerifiedBaseOnlyMergeAsync(
        string repoPath, string baseBranch, JsonNode commit, CancellationToken cancellationToken)
    {
        var parents = commit["parents"]?.AsArray();
        var sha = commit["sha"]?.GetValue<string>();
        if (parents is not { Count: 2 } || string.IsNullOrWhiteSpace(sha) || string.IsNullOrWhiteSpace(baseBranch))
        {
            return false;
        }

        var headParent = parents[0]?["sha"]?.GetValue<string>();
        var baseParent = parents[1]?["sha"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(headParent) || string.IsNullOrWhiteSpace(baseParent))
        {
            return false;
        }

        try
        {
            var onBase = await SendRestAsync(
                HttpMethod.Get,
                $"{repoPath}/compare/{Uri.EscapeDataString(baseBranch)}...{Uri.EscapeDataString(baseParent)}", null, cancellationToken);
            if (onBase?["status"]?.GetValue<string>() is not ("behind" or "identical"))
            {
                return false;
            }

            var fromHead = await ChangedFilesAsync(repoPath, headParent, sha, cancellationToken);
            var fromBase = await ChangedFilesAsync(repoPath, baseParent, sha, cancellationToken);
            return fromHead is not null && fromBase is not null && !fromHead.Overlaps(fromBase);
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>
    /// Files changed from ancestor <paramref name="fromSha"/> to <paramref name="toSha"/> (including rename
    /// sources), or null when the comparison is not a plain descendant or the file list may be truncated.
    /// </summary>
    private async Task<HashSet<string>?> ChangedFilesAsync(
        string repoPath, string fromSha, string toSha, CancellationToken cancellationToken)
    {
        var compare = await SendRestAsync(
            HttpMethod.Get,
            $"{repoPath}/compare/{Uri.EscapeDataString(fromSha)}...{Uri.EscapeDataString(toSha)}", null, cancellationToken);
        var mergeBase = compare?["merge_base_commit"]?["sha"]?.GetValue<string>();
        var files = compare?["files"]?.AsArray();
        if (files is null
            || files.Count >= MaxCompareFiles
            || !string.Equals(mergeBase, fromSha, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            names.Add(file?["filename"]?.GetValue<string>() ?? string.Empty);
            if (file?["previous_filename"]?.GetValue<string>() is { Length: > 0 } previous)
            {
                names.Add(previous);
            }
        }

        return names;
    }

    /// <summary>
    /// Merges the pull request, pinned to the expected head commit so it fails if commits were pushed since the
    /// check. GitHub enforces branch protection; it is never bypassed.
    /// </summary>
    public async Task MergeAsync(
        StoredAgentPullRequest pullRequest, string headSha, string mergeMethod, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["sha"] = headSha, ["merge_method"] = mergeMethod };
        await SendRestAsync(HttpMethod.Put, $"{RestPath(pullRequest)}/merge", body, cancellationToken);
    }

    /// <summary>The phrase that marks a pull request as needing extra human attention before it is merged.</summary>
    public const string CloserLookPhrase = "Needs a closer look";

    /// <summary>True when the text contains <see cref="CloserLookPhrase"/>, ignoring case.</summary>
    public static bool ContainsCloserLookPhrase(string? text) =>
        text is not null && text.Contains(CloserLookPhrase, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when any issue comment, review body or review-thread comment of the pull request contains
    /// <see cref="CloserLookPhrase"/> (case-insensitive, any author).
    /// </summary>
    public async Task<bool> HasCloserLookCommentAsync(
        StoredAgentPullRequest pullRequest, CancellationToken cancellationToken)
    {
        var pullPath = RestPath(pullRequest);
        // The scan walks up to three paginated collections, so cache it: a hit is kept, a miss is rechecked
        // at most once per CloserLookRecheckInterval to protect the GitHub rate limit.
        if (_closerLookCache.TryGetValue(pullPath, out var cached)
            && (cached.Found || DateTimeOffset.UtcNow - cached.CheckedAt < CloserLookRecheckInterval))
        {
            return cached.Found;
        }

        var found = await ScanCloserLookAsync(pullPath, cancellationToken);
        _closerLookCache[pullPath] = (found, DateTimeOffset.UtcNow);
        return found;
    }

    private static readonly TimeSpan CloserLookRecheckInterval = TimeSpan.FromMinutes(5);

    private async Task<bool> ScanCloserLookAsync(string pullPath, CancellationToken cancellationToken)
    {
        var issuePath = pullPath.Replace("/pulls/", "/issues/", StringComparison.Ordinal);
        foreach (var basePath in new[] { $"{issuePath}/comments", $"{pullPath}/reviews", $"{pullPath}/comments" })
        {
            for (var page = 1; ; page++)
            {
                var list = (await SendRestAsync(HttpMethod.Get, $"{basePath}?per_page={PageSize}&page={page}", null, cancellationToken))
                    ?.AsArray() ?? [];
                if (list.Any(item => ContainsCloserLookPhrase(item?["body"]?.GetValue<string>())))
                {
                    return true;
                }

                if (list.Count < PageSize)
                {
                    break;
                }
            }
        }

        return false;
    }

    private static string RestPath(StoredAgentPullRequest pullRequest)
    {
        var segments = new Uri(pullRequest.PullRequest.RepositoryUrl).AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 2)
        {
            throw new InvalidDataException($"Cannot read owner and repository from \"{pullRequest.PullRequest.RepositoryUrl}\".");
        }

        var name = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        return $"repos/{segments[0]}/{name}/pulls/{pullRequest.PullRequest.PullRequestNumber}";
    }

    private async Task<JsonNode?> SendRestAsync(
        HttpMethod method, string path, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub request {method} {path} failed with {(int)response.StatusCode}.");
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public void Dispose() => _httpClient.Dispose();

    private async Task<ThreadsPage> FetchThreadsPageAsync(
        StoredAgentPullRequest pullRequest, string? cursor, CancellationToken cancellationToken,
        bool metadataOnly = false)
    {
        var segments = new Uri(pullRequest.PullRequest.RepositoryUrl).AbsolutePath.Trim('/').Split('/');
        if (segments.Length < 2)
        {
            throw new InvalidDataException($"Cannot read owner and repository from \"{pullRequest.PullRequest.RepositoryUrl}\".");
        }

        var name = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        var body = new JsonObject
        {
            ["query"] = metadataOnly ? PullRequestMetadataQuery : PullRequestQuery,
            ["variables"] = new JsonObject
            {
                ["owner"] = segments[0],
                ["name"] = name,
                ["number"] = pullRequest.PullRequest.PullRequestNumber
            }
        };
        if (!metadataOnly)
        {
            body["variables"]!["cursor"] = cursor;
        }
        var root = await SendGraphQlAsync(body, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
        var node = root["data"]?["repository"]?["pullRequest"]
            ?? throw new InvalidDataException($"Pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var threads = node["reviewThreads"];
        var list = new List<ThreadInfo>();
        foreach (var thread in threads?["nodes"]?.AsArray() ?? [])
        {
            var comments = thread?["comments"];
            var commentList = (comments?["nodes"]?.AsArray() ?? [])
                .Select(comment => ParseComment(comment, thread?["line"]?.GetValue<int>()))
                .OfType<CommentInfo>()
                .ToList();
            list.Add(new ThreadInfo(
                thread?["id"]?.GetValue<string>() ?? string.Empty,
                thread?["isResolved"]?.GetValue<bool>() ?? false,
                thread?["isOutdated"]?.GetValue<bool>() ?? false,
                commentList,
                comments?["pageInfo"]?["hasNextPage"]?.GetValue<bool>() ?? false,
                comments?["pageInfo"]?["endCursor"]?.GetValue<string>()));
        }

        return new ThreadsPage(
            node["state"]?.GetValue<string>() ?? string.Empty,
            node["headRefOid"]?.GetValue<string>() ?? string.Empty,
            node["headRefName"]?.GetValue<string>() ?? string.Empty,
            list,
            threads?["pageInfo"]?["hasNextPage"]?.GetValue<bool>() ?? false,
            threads?["pageInfo"]?["endCursor"]?.GetValue<string>())
        {
            BaseBranch = node["baseRefName"]?.GetValue<string>() ?? string.Empty
        };
    }

    private async Task<CommentsPage> FetchThreadCommentsPageAsync(
        StoredAgentPullRequest pullRequest, string threadId, string cursor, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["query"] = ThreadCommentsQuery,
            ["variables"] = new JsonObject
            {
                ["threadId"] = threadId,
                ["cursor"] = cursor
            }
        };
        var root = await SendGraphQlAsync(body, pullRequest.PullRequest.PullRequestUrl, cancellationToken);
        var thread = root["data"]?["node"]
            ?? throw new InvalidDataException($"Review thread for pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var comments = thread["comments"]
            ?? throw new InvalidDataException($"Review thread for pull request {pullRequest.PullRequest.PullRequestUrl} not found.");
        var line = thread["line"]?.GetValue<int>();
        var commentList = (comments["nodes"]?.AsArray() ?? [])
            .Select(comment => ParseComment(comment, line))
            .OfType<CommentInfo>()
            .ToList();

        return new CommentsPage(
            commentList,
            comments["pageInfo"]?["hasNextPage"]?.GetValue<bool>() ?? false,
            comments["pageInfo"]?["endCursor"]?.GetValue<string>());
    }

    private async Task<JsonNode> SendGraphQlAsync(
        JsonObject body, string pullRequestUrl, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "graphql")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"GitHub GraphQL request failed with {(int)response.StatusCode} for pull request {pullRequestUrl}.");
        }

        var root = JsonNode.Parse(text) ?? throw new InvalidDataException("Empty GitHub response.");
        if (root["errors"] is JsonArray { Count: > 0 } errors)
        {
            throw new InvalidOperationException(
                $"GitHub GraphQL returned errors for {pullRequestUrl}: {errors[0]?["message"]}");
        }

        return root;
    }

    private static CommentInfo? ParseComment(JsonNode? comment, int? line)
    {
        var fullDatabaseId = comment?["fullDatabaseId"]?.ToString();
        if (!long.TryParse(fullDatabaseId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        return new CommentInfo(
            id,
            comment?["path"]?.GetValue<string>() ?? string.Empty,
            line,
            comment?["body"]?.GetValue<string>() ?? string.Empty,
            comment?["author"]?["login"]?.GetValue<string>() ?? string.Empty);
    }

    private sealed record CommentInfo(long Id, string Path, int? Line, string Body, string Author);
    private sealed record ThreadInfo(
        string Id, bool IsResolved, bool IsOutdated, List<CommentInfo> Comments,
        bool HasNextCommentPage, string? CommentEndCursor);
    private sealed record CommentsPage(List<CommentInfo> Comments, bool HasNextPage, string? EndCursor);
    private sealed record ThreadsPage(
        string State, string HeadSha, string HeadBranch, List<ThreadInfo> Threads, bool HasNextPage, string? EndCursor)
    {
        public string BaseBranch { get; init; } = string.Empty;
    }
}
