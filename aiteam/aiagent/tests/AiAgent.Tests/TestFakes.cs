using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.Repositories;

namespace AiAgent.Tests;

internal static class ListExtensions
{
    public static T AddReturn<T>(this List<T> list, T item) { list.Add(item); return item; }
}

internal sealed class FakePullRequests : IAgentPullRequestRepository
{
    public List<AgentPullRequestRecord> Records { get; } = [];

    /// <summary>State by pull request URL; rows without an entry are Open.</summary>
    public Dictionary<string, PullRequestState> States { get; } = [];

    /// <summary>Every <see cref="MarkState"/> call, by row id (the 1-based index into <see cref="Records"/>).</summary>
    public List<(long Id, PullRequestState State)> Marks { get; } = [];

    public void Record(AgentPullRequestRecord pr) => Records.Add(pr);
    public IReadOnlyList<AgentPullRequestRecord> GetForAgent(long agentId) => Records.Where(r => r.AgentId == agentId).ToList();
    public IReadOnlyList<AgentPullRequestRecord> GetAll() => Records.ToList();

    public IReadOnlyList<StoredAgentPullRequest> GetAllStored() =>
        Records.Select((pr, index) => new StoredAgentPullRequest(
            index + 1, pr, States.GetValueOrDefault(pr.PullRequestUrl, PullRequestState.Open))).ToList();

    public void MarkState(long id, PullRequestState state)
    {
        Marks.Add((id, state));
        States[Records[(int)id - 1].PullRequestUrl] = state;
    }
}

internal sealed class FakeMerge(HashSet<string> merged) : IPullRequestMergeChecker
{
    public Task<bool> IsMergedAsync(string token, AgentPullRequestRecord pr, CancellationToken ct) =>
        Task.FromResult(merged.Contains(pr.PullRequestUrl));
}
