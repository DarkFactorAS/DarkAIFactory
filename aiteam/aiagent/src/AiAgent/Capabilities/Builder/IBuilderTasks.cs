using AiAgent.Core;

namespace AiAgent.Capabilities.Builder;

/// <summary>The task operations the Builder needs. Labels are task flags and statuses are flow step keys.</summary>
internal interface IBuilderTasks : IDisposable
{
    Task<IReadOnlyList<BuilderIssue>> FindWorkAsync(TaskQuery query, CancellationToken cancellationToken);
    Task<BuilderIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken);
    Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken);
    Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken);
}

/// <summary><see cref="IBuilderTasks"/> over the task store.</summary>
internal sealed class BuilderTaskTracker(ITaskStore store) : IBuilderTasks
{
    private readonly DbTaskTracker _tracker = new(store);

    public Task<IReadOnlyList<BuilderIssue>> FindWorkAsync(TaskQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BuilderIssue>>(store.Search(query).Select(Map).ToList());

    public Task<BuilderIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult(Map(DbTaskTracker.Require(store, issueKey)));

    public Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken) =>
        _tracker.GetCommentsAsync(issueKey, cancellationToken);

    public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken) =>
        _tracker.AddLabelAsync(issueKey, label, cancellationToken);

    public Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken) =>
        _tracker.RemoveLabelAsync(issueKey, label, cancellationToken);

    public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken) =>
        _tracker.AddCommentAsync(issueKey, text, cancellationToken);

    public Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken) =>
        _tracker.TransitionToAsync(issueKey, statusName, cancellationToken);

    public void Dispose()
    {
    }

    private static BuilderIssue Map(WorkTask task) =>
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
