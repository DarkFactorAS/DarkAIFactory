using AiAgent.Core;
using AiAgent.Metrics;
using AiAgent.Repositories;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>
/// ScrumMaster capability: moves tasks between flow steps. Per cycle and project of the agent it recovers pull requests
/// that were opened but not recorded, then applies every automatic move defined in <c>task_flow_steps</c>
/// (<c>auto_advance_to</c> / <c>auto_advance_when</c>): by default Backlog/To Do → Selected for Development when all
/// blockers are done, and In Review → Done when all pull requests are merged. Once per cycle a backfill step records
/// the merge commit SHA and base branch of merged pull requests (<see cref="MergeCommitBackfill"/>). It never talks to Jira.
/// </summary>
public sealed class ScrumMasterCapability(
    Func<ScrumMasterConfig> loadConfig,
    ITaskTracker tasks,
    IAgentPullRequestRepository pullRequests,
    IPullRequestMergeChecker mergeChecker,
    Func<string, Uri?> resolveRepository,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null,
    IPullRequestCleaner? pullRequestCleaner = null,
    Func<string, string?>? resolveWebsite = null) : IAgentCapability
{
    private const string Source = "ScrumMaster";

    // The capability instance is long-lived, so the backfill cursor survives between cycles.
    private readonly MergeCommitBackfill backfill = new(pullRequests, mergeChecker);

    public AgentCapabilityKind Kind => AgentCapabilityKind.ScrumMaster;

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        var config = loadConfig();
        var record = (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance).Bind(context, Kind);
        var recovery = new PullRequestTrackingRecovery(context.AgentId, tasks, pullRequests, resolveRepository, record);
        var closer = new PullRequestCloser(
            tasks, pullRequests,
            (pullRequest, token) => mergeChecker.IsMergedAsync(config.GitHubToken, pullRequest, token), record, resolveWebsite);
        var unblocker = new BlockedIssueUnblocker(config, tasks, record);
        var blockedByLabels = new BlockedByLabelSync(tasks);
        var wontFix = pullRequestCleaner is null
            ? null
            : new WontFixCleanup(tasks, pullRequests, pullRequestCleaner, config.GitHubToken);
        var moves = config.AutomaticMoves.ToList();
        foreach (var projectKey in context.ProjectKeys)
        {
            await RunStepAsync($"pull request recovery for {projectKey}",
                () => recovery.RecoverAsync(projectKey, cancellationToken), cancellationToken);
            await RunStepAsync($"blocked-by labels for {projectKey}",
                () => blockedByLabels.SyncAsync(projectKey, cancellationToken), cancellationToken);
            if (wontFix is not null)
            {
                await RunStepAsync($"won't fix cleanup for {projectKey}",
                    () => wontFix.RunAsync(projectKey, config.DoneStep, cancellationToken), cancellationToken);
            }

            // A task moves at most one step per cycle, so a chain of automatic moves is visible step by step.
            var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (step, target, when) in moves)
            {
                var name = $"{step.Key} → {target} for {projectKey}";
                await RunStepAsync(name, async () => moved.UnionWith(when switch
                {
                    TaskAutoAdvance.BlockersDone =>
                        await unblocker.UnblockAsync(projectKey, step.Key, target, cancellationToken, moved),
                    TaskAutoAdvance.PullRequestsMerged =>
                        await closer.CloseMergedAsync(projectKey, step.Key, target, cancellationToken, moved),
                    _ => []
                }), cancellationToken);
            }
        }

        await RunStepAsync("merge commit backfill", () => backfill.RunAsync(config.GitHubToken, cancellationToken), cancellationToken);
    }

    private static async Task RunStepAsync(string name, Func<Task> step, CancellationToken cancellationToken)
    {
        try
        {
            await step();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.ERROR, Source, $"ScrumMaster {name} failed: {exception.Message}");
        }
    }
}
