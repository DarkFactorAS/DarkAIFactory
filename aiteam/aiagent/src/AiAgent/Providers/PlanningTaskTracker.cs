using AiAgent.Core;

namespace AiAgent.Providers;

/// <summary>The task operations of the Planning capability. Labels are task flags and statuses are flow step keys.</summary>
internal interface IPlanningTasks
{
    Task<IReadOnlyList<JiraIssue>> SearchAsync(TaskQuery query, CancellationToken cancellationToken);
    Task<JiraIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<TaskComment>> GetConversationAsync(string issueKey, CancellationToken cancellationToken);
    Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken);
    Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken);
    /// <summary>
    /// Creates a sub-task. A <paramref name="correlationId"/> lets a rerun find a sub-task that was created before a
    /// failure (<see cref="FindTaskByCorrelationIdAsync"/>) instead of creating it again.
    /// </summary>
    Task<string> CreateSubtaskAsync(
        string parentKey, string summary, string description, CancellationToken cancellationToken,
        string? correlationId = null);
    Task<string> CreateTaskAsync(
        string projectKey, string summary, string description, string correlationId, CancellationToken cancellationToken);
    Task<string?> FindTaskByCorrelationIdAsync(string projectKey, string correlationId, CancellationToken cancellationToken);
    Task LinkIssuesAsync(string blockerKey, string blockedKey, CancellationToken cancellationToken);
}

/// <summary><see cref="IPlanningTasks"/> over the task store.</summary>
internal sealed class PlanningTaskTracker(ITaskStore store) : IPlanningTasks
{
    /// <summary>Step of the sub-tasks Planning creates (Backlog); it moves them to Selected itself once they are ready.</summary>
    public const string SubtaskStep = TaskFlowSteps.Backlog;

    /// <summary>Step of the tasks created for <c>create_tasks</c>; a human moves them on.</summary>
    public const string CreatedTaskStep = TaskFlowSteps.Backlog;

    private readonly DbTaskTracker _tracker = new(store);

    public Task<IReadOnlyList<JiraIssue>> SearchAsync(TaskQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JiraIssue>>(store.Search(query).Select(Map).ToList());

    public Task<JiraIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult(Map(DbTaskTracker.Require(store, issueKey)));

    public Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken) =>
        _tracker.GetCommentsAsync(issueKey, cancellationToken);

    public Task<IReadOnlyList<TaskComment>> GetConversationAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult(store.GetComments(issueKey));

    public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken) =>
        _tracker.AddLabelAsync(issueKey, label, cancellationToken);

    public Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken) =>
        _tracker.RemoveLabelAsync(issueKey, label, cancellationToken);

    public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken) =>
        _tracker.AddCommentAsync(issueKey, text, cancellationToken);

    public Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken) =>
        _tracker.TransitionToAsync(issueKey, statusName, cancellationToken);

    public Task<string> CreateSubtaskAsync(
        string parentKey, string summary, string description, CancellationToken cancellationToken,
        string? correlationId = null)
    {
        var parent = DbTaskTracker.Require(store, parentKey);
        return Task.FromResult(store.Create(new NewWorkTask(
            parent.ProjectKey, summary, description, SubtaskStep, TaskIssueTypes.SubTask, parent.Key,
            CorrelationId: correlationId)).Key);
    }

    public Task<string> CreateTaskAsync(
        string projectKey, string summary, string description, string correlationId, CancellationToken cancellationToken) =>
        Task.FromResult(store.Create(new NewWorkTask(
            projectKey, summary, description, CreatedTaskStep, CorrelationId: correlationId)).Key);

    public Task<string?> FindTaskByCorrelationIdAsync(
        string projectKey, string correlationId, CancellationToken cancellationToken) =>
        Task.FromResult(store.FindByCorrelation(projectKey, correlationId)?.Key);

    public Task LinkIssuesAsync(string blockerKey, string blockedKey, CancellationToken cancellationToken)
    {
        store.Link(blockerKey, blockedKey);
        return Task.CompletedTask;
    }

    private static JiraIssue Map(WorkTask task) =>
        new(task.Key, task.Title, task.Description, task.StepKey)
        {
            UpdatedAt = task.Updated.ToString("O"),
            Labels = task.Flags,
            Blockers = task.Blockers.Select(blocker =>
                new JiraBlocker(blocker.Key, blocker.StepKey, blocker.Category)).ToArray(),
            ParentKey = task.IsSubTask ? task.ParentKey : null,
            IssueTypeName = task.IssueType
        };
}
