using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Capabilities.Review;

/// <summary>An unresolved, current inline review comment left by the configured reviewer.</summary>
public sealed record ReviewComment(
    long Id,
    long PullRequestId,
    long PullRequestNumber,
    string Path,
    int? Line,
    string Body,
    string Author,
    string HeadSha,
    string ThreadId = "");

public sealed record ReviewThreadMember(long Id, string ThreadId, string Status);

/// <summary>
/// Unresolved comments of a pull request: the actionable ones, the total count, how many of the reviewer's were
/// already handled (Resolved) or failed (Failed / attempts exhausted), and comment counts per other author.
/// </summary>
public sealed record ReviewCommentScan(
    IReadOnlyList<ReviewComment> Actionable,
    int OpenComments,
    int HandledComments,
    int FailedComments,
    IReadOnlyDictionary<string, int> OtherAuthors)
{
    public IReadOnlyList<ReviewThreadMember> ThreadMembers { get; init; } = [];

    public static ReviewCommentScan Empty { get; } = new([], 0, 0, 0, new Dictionary<string, int>());
}

/// <summary>
/// Given-up review comments of one task over all of its scanned pull requests in a cycle, and the pull requests
/// that have any.
/// </summary>
public sealed record ReviewStuckScan(int FailedComments, IReadOnlyList<AgentPullRequestRecord> StuckPullRequests)
{
    public static ReviewStuckScan Empty { get; } = new(0, []);

    /// <summary>Pull requests whose build is still red after the CI fix attempts were used up, with the diagnosis.</summary>
    public IReadOnlyList<(AgentPullRequestRecord PullRequest, string Diagnosis)> CiStuck { get; init; } = [];

    /// <summary>True when the task has given-up review comments or a red build the agent gave up on.</summary>
    public bool IsStuck => FailedComments > 0 || CiStuck.Count > 0;

    public ReviewStuckScan Add(AgentPullRequestRecord pullRequest, int failedComments) =>
        failedComments > 0
            ? this with { FailedComments = FailedComments + failedComments, StuckPullRequests = [.. StuckPullRequests, pullRequest] }
            : this;

    public ReviewStuckScan AddCi(AgentPullRequestRecord pullRequest, string diagnosis) =>
        this with { CiStuck = [.. CiStuck, (pullRequest, diagnosis)] };
}

/// <summary>Settings of the Review capability.</summary>
public sealed record ReviewOptions(
    string RepositoryToken,
    string ReviewerLogin,
    int MaxAttempts = 3,
    string? CopilotToken = null,
    string? WorkspaceRoot = null)
{
    /// <summary>Maximum duration of one runner call (LLM run plus build and test) for one review comment.</summary>
    public TimeSpan RunnerTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>GitHub merge method: merge, squash or rebase.</summary>
    public string MergeMethod { get; init; } = "squash";

    /// <summary>Phrase in a reviewer comment or review that recommends approval.</summary>
    public string ApprovalPhrase { get; init; } = AutoMergePolicy.DefaultApprovalPhrase;

    /// <summary>Path prefixes of agent code; a pull request changing any of them is never merged automatically.</summary>
    public IReadOnlyList<string> AgentCodePaths { get; init; } = AutoMergePolicy.DefaultAgentCodePaths;

    /// <summary>Jira label set by the dashboard to request the merge of a pull request (workflow label MergeRequestedLabel).</summary>
    public string MergeRequestedLabel { get; init; } = "aiagent-merge-requested";

    /// <summary>Jira label added when a merge request fails (workflow label FailureLabel).</summary>
    public string FailureLabel { get; init; } = "aiagent-failed";

    /// <summary>
    /// When true (default), the review agent edits the code of a pull request whose build fails with a code error.
    /// Diagnosis, re-runs of infrastructure failures and the hand-over comment happen either way. AIAGENT_CI_FIX=off.
    /// </summary>
    public bool FixCiFailures { get; init; } = true;

    /// <summary>CI fix attempts per pull request before the task is flagged review stuck. AIAGENT_CI_FIX_ATTEMPTS.</summary>
    public int CiFixMaxAttempts { get; init; } = CiFailurePolicy.DefaultMaxAttempts;
}

/// <summary>Facts about a pull request that decide whether it may be merged automatically.</summary>
public sealed record PullRequestMergeInfo(
    bool IsDraft, string MergeableState, string HeadSha, string HeadBranch, IReadOnlyList<string> ChangedFiles)
{
    /// <summary>Base (parent) branch the pull request merges into.</summary>
    public string BaseBranch { get; init; } = string.Empty;

    /// <summary>Number of commits the base branch has that the head branch lacks; 0 when up to date.</summary>
    public int BehindBy { get; init; }

    /// <summary>Null when every check run and commit status on the head is green; otherwise why it is not.</summary>
    public string? ChecksProblem { get; init; }

    /// <summary>True when <see cref="ChecksProblem"/> is only that checks are still running (not red).</summary>
    public bool ChecksPending { get; init; }

    /// <summary>The reviewer recommended approval after the latest non-merge commit.</summary>
    public bool ReviewerApproved { get; init; }

    /// <summary>The base branch requires the merge queue: a direct merge is refused and the PR must be enqueued.</summary>
    public bool MergeQueueRequired { get; init; }

    /// <summary>The pull request is already waiting in the merge queue.</summary>
    public bool InMergeQueue { get; init; }

    /// <summary>GraphQL node id of the pull request (needed to enqueue it).</summary>
    public string NodeId { get; init; } = string.Empty;

    /// <summary>The latest merge-queue event is a removal (the queue dequeued the PR after it was added).</summary>
    public bool DequeuedAfterLastEnqueue { get; init; }

    /// <summary>Reason GitHub gave for the dequeue, when known.</summary>
    public string? DequeueReason { get; init; }
}

/// <summary>Rules deciding whether the Review capability may merge a pull request.</summary>
public static class AutoMergePolicy
{
    /// <summary>Head-branch prefix of a parent task's integration branch (see JiraWorkflowRules.ParentBranchName).</summary>
    public const string ParentBranchPrefix = "aiagent/parent/";

    public const string DefaultApprovalPhrase = "Approval recommended";

    /// <summary>
    /// The agent itself, its shared libraries, configuration and database schema, plus the instructions and workflows
    /// that steer it. The dashboard (<c>aiteam/aidashboard/</c>) is deliberately not listed so its pull requests can be
    /// merged automatically.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultAgentCodePaths =
    [
        "aiteam/aiagent/", "aiteam/shared/", "aiteam/config/", "aiteam/aiteam-dbmigration/", "aiteam/dbmigration/",
        "aiteam/aiworker/", "aiteam/aireviewworker/", "aiteam/aimanager/", "aiteam/aijiramanager/",
        "aiteam/docker-compose.yml", ".agents/", "AGENTS.md", "CLAUDE.md", ".github/"
    ];

    /// <summary>
    /// <c>clean</c> is always acceptable. With a required merge queue, <c>blocked</c> (the queue is the pending
    /// requirement) and <c>has_hooks</c> are acceptable too.
    /// </summary>
    public static bool IsMergeableStateAcceptable(PullRequestMergeInfo info) =>
        string.Equals(info.MergeableState, "clean", StringComparison.OrdinalIgnoreCase)
        || (info.MergeQueueRequired
            && (string.Equals(info.MergeableState, "blocked", StringComparison.OrdinalIgnoreCase)
                || string.Equals(info.MergeableState, "has_hooks", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// True for the pull request of a sub-task: its base is the parent task's integration branch. These are merged
    /// as soon as they are ready; the final check happens when the parent task's own pull request is merged.
    /// </summary>
    public static bool IsSubTaskPullRequest(string? baseBranch) =>
        baseBranch is not null && baseBranch.StartsWith(ParentBranchPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsSubTaskPullRequest(PullRequestMergeInfo info) => IsSubTaskPullRequest(info.BaseBranch);

    /// <summary>
    /// Returns null when the pull request may be merged, otherwise the reason it may not. When GitHub review is
    /// turned off (<paramref name="reviewEnabled"/> false), missing review comments, missing approval and
    /// unresolved or failed review comments do not block; every other check still applies.
    /// </summary>
    public static string? BlockReason(
        PullRequestMergeInfo info, int totalThreads, int unresolvedThreads, int failedCount,
        IReadOnlyList<string> agentCodePaths, bool closerLookRequested = false,
        bool reviewEnabled = true)
    {
        if (info.IsDraft)
        {
            return "the pull request is a draft";
        }

        if (info.InMergeQueue)
        {
            return "the pull request is already in the merge queue";
        }

        if (!IsMergeableStateAcceptable(info))
        {
            return $"mergeable state is '{info.MergeableState}', not 'clean'";
        }

        if (info.BehindBy > 0)
        {
            return $"the branch is {info.BehindBy} commit(s) behind '{info.BaseBranch}'";
        }

        if (info.ChecksProblem is not null)
        {
            return $"builds are not green: {info.ChecksProblem}";
        }

        if (reviewEnabled && totalThreads == 0 && !info.ReviewerApproved)
        {
            return closerLookRequested
                ? "the pull request needs a closer look and has no review comments and no reviewer approval"
                : "the pull request has no review comments and no reviewer approval";
        }

        if (reviewEnabled && (unresolvedThreads != 0 || failedCount != 0))
        {
            return "review comments are not all resolved";
        }

        if (info.HeadBranch.StartsWith(ParentBranchPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return "it is the pull request of a parent task with sub-tasks";
        }

        if (IsSubTaskPullRequest(info))
        {
            return null;
        }

        var agentFile = info.ChangedFiles.FirstOrDefault(file => agentCodePaths.Any(prefix =>
            file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        return agentFile is null ? null : $"it changes agent code ('{agentFile}')";
    }
}

public enum FixOutcome { Skipped, NoChanges, Failed, Pushed }

/// <summary>Result of fixing a pull request's comments; counts are per comment.</summary>
public sealed record FixResult(
    FixOutcome Outcome, string? Error = null, int PushedCount = 0, int FailedCount = 0, bool QuarantineWorkspace = false);

public interface IFixRunner
{
    Task RunAsync(string workspacePath, string prompt, CancellationToken cancellationToken);
}

public interface IProjectCommandRunner
{
    /// <summary>Runs a shell command; returns null on success or a failure description.</summary>
    Task<string?> RunAsync(string command, string workspacePath, CancellationToken cancellationToken);
}

public interface IReviewThreadResolver
{
    /// <summary>Resolves the review thread on GitHub.</summary>
    Task ResolveThreadAsync(StoredAgentPullRequest pullRequest, string threadId, CancellationToken cancellationToken);

    /// <summary>Posts a reply in the review thread on GitHub.</summary>
    Task ReplyToThreadAsync(StoredAgentPullRequest pullRequest, string threadId, string body, CancellationToken cancellationToken);
}

/// <summary>Persistence of per-comment attempts (agent_review_attempts).</summary>
public interface IReviewAttemptStore
{
    /// <summary>
    /// Comments that are finished (Resolved/Failed) or have used up their attempts, with their status
    /// (comment id to status).
    /// </summary>
    IReadOnlyDictionary<long, string> GetHandledComments(long pullRequestId, int maxAttempts);
    IReadOnlyDictionary<long, int> GetAttempts(long pullRequestId, IReadOnlyCollection<long> commentIds);
    void Record(
        long agentId, long pullRequestId, IReadOnlyCollection<long> commentIds, string status, bool countAttempt,
        string? error);
}
