using System.Collections.Concurrent;
using System.Net;
using AiAgent.Core;
using AiAgent.Metrics;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Jira;

/// <summary>
/// Jira capability: an optional mirror of the agent's tasks to Jira. It creates new Jira issues, keeps summary,
/// description, labels (the task flags) and status (the flow step's <c>jira_status</c>) in step, and posts new task
/// comments. Existing Jira labels are imported once before a migrated task is enabled for local processing.
/// Without Jira settings (base URL, email, API token) it does nothing. Tasks are identified by the project key; the
/// Jira calls use the project's optional Jira project key, and projects without one are skipped.
/// <c>loadJiraProjectKeys</c> maps project key to Jira project key; without it both keys are the same.
/// </summary>
public sealed class JiraCapability(
    Func<JiraCapabilityConfig?> loadConfig,
    Func<JiraCapabilityConfig, IJiraMirrorClient> createClient,
    ITaskStore store,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null,
    Func<IReadOnlyDictionary<string, string>>? loadJiraProjectKeys = null) : IAgentCapability
{
    private const string Source = "JiraMirror";
    private int _notConfiguredLogged;

    /// <summary>Task id to the mirror hash at the time Jira rejected it with a 4xx; in-process only, lost on restart.</summary>
    private readonly ConcurrentDictionary<long, string> _rejected = new();

    public AgentCapabilityKind Kind => AgentCapabilityKind.Jira;

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        var config = loadConfig();
        if (config is null)
        {
            if (Interlocked.Exchange(ref _notConfiguredLogged, 1) == 0)
            {
                AgentLog.LogOutput(
                    DFLogLevel.INFO, Source,
                    "Jira is not configured (Jira.JiraBaseUrl, Jira.JiraEmail, Jira.JiraApiToken); tasks are not mirrored.");
            }

            return;
        }

        Interlocked.Exchange(ref _notConfiguredLogged, 0);
        var jiraStatuses = store.GetSteps().ToDictionary(step => step.Key, step => step.JiraStatus, StringComparer.Ordinal);
        var jiraKeys = loadJiraProjectKeys?.Invoke();
        var mirrored = context.ProjectKeys;
        if (jiraKeys is not null)
        {
            mirrored = context.ProjectKeys.Where(key => !string.IsNullOrWhiteSpace(JiraKeyFor(jiraKeys, key))).ToList();
            foreach (var skipped in context.ProjectKeys.Except(mirrored, StringComparer.OrdinalIgnoreCase))
            {
                AgentLog.LogOutput(DFLogLevel.DEBUG, Source, $"Project {skipped} has no Jira project key; not mirrored to Jira.");
            }
        }

        var withComments = store.TasksWithUnsyncedComments(mirrored);
        var pending = store.Search(new TaskQuery(mirrored) { Order = TaskOrder.UpdatedAscending })
            .Select(task => (Task: task, Hash: TaskMirrorHash.Compute(task, jiraStatuses.GetValueOrDefault(task.StepKey))))
            .Select(item => (item.Task, item.Hash, Signature: RejectionSignature(item.Task.Id, item.Hash, withComments)))
            .Where(item => !IsSkippedAsRejected(item.Task.Id, item.Signature))
            .Where(item => !item.Task.JiraLabelsSynced || item.Task.JiraKey is null || withComments.Contains(item.Task.Id) ||
                item.Task.JiraSyncedHash != item.Hash)
            .Take(JiraCapabilityConfig.MaxTasksPerCycle)
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }

        var jira = createClient(config);
        var record = (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance).Bind(context, Kind);
        try
        {
            foreach (var (task, _, signature) in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Two agents mirroring the same project must not both create the Jira issue.
                using var claim = context.ClaimLock.TryAcquire(context.AgentId, $"jira-mirror-{task.Key}");
                if (claim is null)
                {
                    continue;
                }

                try
                {
                    await record(task.Key, async run =>
                    {
                        if (await MirrorAsync(
                                jira, task.Id, jiraStatuses, cancellationToken,
                                jiraKeys is null ? null : JiraKeyFor(jiraKeys, task.ProjectKey)))
                        {
                            run.Succeed();
                        }
                        else
                        {
                            run.Discard();
                        }
                    });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (JiraRequestException exception) when (IsRejection(exception.StatusCode))
                {
                    _rejected[task.Id] = signature;
                    AgentLog.LogOutput(
                        DFLogLevel.ERROR, Source,
                        $"Jira rejected {task.Key} ({exception.Operation} {exception.Key}, HTTP {(int)exception.StatusCode!}): {exception.Details}. Skipping until the task changes or the agent restarts.");
                }
                catch (Exception exception)
                {
                    AgentLog.LogOutput(
                        DFLogLevel.ERROR, Source, $"Could not mirror {task.Key} to Jira: {exception.Message}. Retrying next cycle.");
                }
            }
        }
        finally
        {
            (jira as IDisposable)?.Dispose();
        }
    }

    /// <summary>The mirror hash plus the unsynced comments, so a new comment makes a rejected task eligible again.</summary>
    private string RejectionSignature(long taskId, string hash, IReadOnlySet<long> withComments) =>
        withComments.Contains(taskId)
            ? $"{hash}|{string.Join(',', store.GetUnsyncedComments(taskId).Select(comment => comment.Id))}"
            : hash;

    private static bool IsRejection(HttpStatusCode? statusCode) =>
        statusCode is { } code && (int)code is >= 400 and <= 499 and not 429;

    /// <summary>True while the task is unchanged since Jira rejected it; a changed task is forgotten and tried again.</summary>
    private bool IsSkippedAsRejected(long taskId, string hash)
    {
        if (!_rejected.TryGetValue(taskId, out var rejectedHash))
        {
            return false;
        }

        if (rejectedHash == hash)
        {
            return true;
        }

        _rejected.TryRemove(taskId, out _);
        return false;
    }

    private static string? JiraKeyFor(IReadOnlyDictionary<string, string> jiraKeys, string projectKey) =>
        jiraKeys.FirstOrDefault(pair => string.Equals(pair.Key, projectKey, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Writes one task to Jira. Returns false when nothing could be done yet (sub-task of an unmirrored parent).</summary>
    internal async Task<bool> MirrorAsync(
        IJiraMirrorClient jira, long taskId, IReadOnlyDictionary<string, string?> jiraStatuses,
        CancellationToken cancellationToken, string? jiraProjectKey = null)
    {
        // Re-read under the claim: another agent may have mirrored it since the search.
        var task = store.FindById(taskId);
        if (task is null)
        {
            return false;
        }

        var jiraStatus = jiraStatuses.GetValueOrDefault(task.StepKey);
        var jiraKey = task.JiraKey;
        if (!task.JiraLabelsSynced)
        {
            if (jiraKey is null)
            {
                return false;
            }

            var labelsNotYetImportedHash = TaskMirrorHash.Compute(task with { Flags = [] }, jiraStatus);
            var hasUnchangedMigrationBaseline = string.Equals(
                task.JiraSyncedHash, labelsNotYetImportedHash, StringComparison.Ordinal);
            var jiraLabels = (await jira.GetLabelsAsync(jiraKey, cancellationToken))
                .Select(label => label.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var mergedFlags = task.Flags.Concat(jiraLabels).Distinct(StringComparer.Ordinal).ToArray();
            var importedLabelsHash = TaskMirrorHash.Compute(task with { Flags = mergedFlags }, jiraStatus);
            store.ReconcileJiraFlagsAndSync(
                task, jiraLabels, hasUnchangedMigrationBaseline ? importedLabelsHash : task.JiraSyncedHash);
            task = store.FindById(task.Id);
            if (task is null || !task.JiraLabelsSynced)
            {
                return false;
            }
        }

        var hash = TaskMirrorHash.Compute(task, jiraStatus);
        if (jiraKey is null)
        {
            string? parentJiraKey = null;
            if (task.IsSubTask && task.ParentKey is { } parentKey)
            {
                parentJiraKey = store.Find(parentKey)?.JiraKey;
                if (parentJiraKey is null)
                {
                    return false;
                }
            }

            jiraKey = await jira.CreateIssueAsync(
                jiraProjectKey ?? task.ProjectKey, task.Title, task.Description, task.Flags, parentJiraKey, cancellationToken);
            if (!store.SetJiraKey(task.Id, jiraKey))
            {
                AgentLog.LogOutput(
                    DFLogLevel.WARNING, Source,
                    $"{task.Key} got a Jira key from another agent while {jiraKey} was being created; {jiraKey} is a duplicate.");
                return false;
            }

            AgentLog.LogOutput(DFLogLevel.INFO, Source, $"Created Jira issue {jiraKey} for {task.Key}.");
            if (jiraStatus is not null)
            {
                await jira.TransitionToAsync(jiraKey, jiraStatus, cancellationToken);
            }
        }
        else if (task.JiraSyncedHash != hash)
        {
            await jira.UpdateIssueAsync(jiraKey, task.Title, task.Description, task.Flags, cancellationToken);
            if (jiraStatus is not null)
            {
                await jira.TransitionToAsync(jiraKey, jiraStatus, cancellationToken);
            }
        }

        foreach (var comment in store.GetUnsyncedComments(task.Id))
        {
            await jira.AddCommentAsync(jiraKey, $"{comment.Author}: {comment.Body}", cancellationToken);
            store.MarkCommentSynced(comment.Id);
        }

        store.SetJiraSyncedHash(task.Id, hash);
        return true;
    }
}
