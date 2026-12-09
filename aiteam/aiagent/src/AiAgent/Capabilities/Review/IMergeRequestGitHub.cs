using AiAgent.Repositories;

namespace AiAgent.Capabilities.Review;

/// <summary>GitHub operations needed to carry out a human-requested merge.</summary>
public interface IMergeRequestGitHub
{
    Task<IReadOnlyList<StoredAgentPullRequest>> ListOpenPullRequestsAsync(
        IEnumerable<StoredAgentPullRequest> pullRequests, CancellationToken cancellationToken);

    Task<PullRequestMergeInfo> GetMergeInfoAsync(
        StoredAgentPullRequest pullRequest, string approvalPhrase, CancellationToken cancellationToken);

    Task MergeAsync(
        StoredAgentPullRequest pullRequest, string headSha, string mergeMethod, CancellationToken cancellationToken);

    /// <summary>Hands the pull request to the merge queue, pinned to the head commit.</summary>
    Task EnqueueAsync(
        StoredAgentPullRequest pullRequest, string nodeId, string headSha, CancellationToken cancellationToken);

    /// <summary>GitHub state (OPEN, MERGED, CLOSED) of each pull request, keyed by stored id.</summary>
    Task<IReadOnlyDictionary<long, string>> ListPullRequestStatesAsync(
        IEnumerable<StoredAgentPullRequest> pullRequests, CancellationToken cancellationToken);
}
