using AiAgent.Core;
using AiAgent.Metrics;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Jira;

/// <summary>
/// Jira capability: an optional mirror of the agent's tasks to Jira. It creates new Jira issues, keeps summary,
/// description, labels (the task flags) and status (the flow step's <c>jira_status</c>) in step, and posts new task
/// comments. Existing Jira labels are imported once before a migrated task is enabled for local processing.
/// Without Jira settings (base URL, email, API token) it does nothing.
/// </summary>
public sealed class JiraCapability(
    Func<JiraCapabilityConfig?> loadConfig,
    Func<JiraCapabilityConfig, IJiraMirrorClient> createClient,
    ITaskStore store,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null) : IAgentCapability
{
    private const string Source = "JiraMirror";
    private int _notConfiguredLogged;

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
        var withComments = store.TasksWithUnsyncedComments(context.ProjectKeys);
        var pending = store.Search(new TaskQuery(context.ProjectKeys) { Order = TaskOrder.UpdatedAscending })
            .Where(task => !task.JiraLabelsSynced || task.JiraKey is null || withComments.Contains(task.Id) ||
                task.JiraSyncedHash != TaskMirrorHash.Compute(task, jiraStatuses.GetValueOrDefault(task.StepKey)))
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
            foreach (var task in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Two agents mirroring the same project must not both create the Jira issue.
                using var claim = context.ClaimLock.TryAcquire(context.AgentId, $"jira-mirror-{task.Key}", task.Key);
                if (claim is null)
                {
                    continue;
                }

                try
                {
                    await record(task.Key, async run =>
                    {
                        if (await MirrorAsync(jira, task.Id, jiraStatuses, cancellationToken))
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

    /// <summary>Writes one task to Jira. Returns false when nothing could be done yet (sub-task of an unmirrored parent).</summary>
    internal async Task<bool> MirrorAsync(
        IJiraMirrorClient jira, long taskId, IReadOnlyDictionary<string, string?> jiraStatuses,
        CancellationToken cancellationToken)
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
                task.ProjectKey, task.Title, task.Description, task.Flags, parentJiraKey, cancellationToken);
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
