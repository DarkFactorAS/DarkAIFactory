using AiAgent.Core;
using AiAgent.Repositories;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// Records the merge commit SHA and base branch of merged pull requests. It is the one code path that stores them, so
/// it covers every merge path (merge handler, closer, won't fix cleanup, review sync, merge queue, manual merges, old
/// rows). It reads at most <see cref="MaxPerCycle"/> rows per run, round-robin by id so rows that always fail cannot
/// starve the others. Errors are logged and never block anything; a row without a result stays unset and is retried.
/// </summary>
internal sealed class MergeCommitBackfill(IAgentPullRequestRepository pullRequests, IPullRequestMergeChecker checker)
{
    public const int MaxPerCycle = 20;
    private const string Source = "ScrumMaster";

    private long cursor = 0;

    /// <summary>Returns the number of rows whose merge commit was stored.</summary>
    public async Task<int> RunAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return 0;
        }

        var rows = pullRequests.GetMergedWithoutSha(cursor, MaxPerCycle);
        cursor = rows.Count < MaxPerCycle ? 0 : rows[^1].Id;

        var stored = 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var commit = await checker.GetMergeCommitAsync(token, row.PullRequest, ct);
                if (commit?.Sha is { } sha)
                {
                    pullRequests.SetMergeCommit(row.Id, sha, commit.BaseRef);
                    stored++;
                }
                else
                {
                    AgentLog.LogOutput(DFLogLevel.DEBUG, Source,
                        $"No merge commit yet for {row.PullRequest.PullRequestUrl}; it is retried later.");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AgentLog.LogOutput(DFLogLevel.WARNING, Source,
                    $"Could not read the merge commit of {row.PullRequest.PullRequestUrl}: {ex.Message}");
            }
        }

        return stored;
    }
}
