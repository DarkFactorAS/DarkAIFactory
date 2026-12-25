namespace AiAgent.Core;

/// <summary>A task as the Review and ScrumMaster capabilities see it. <see cref="StatusName"/> is the flow step key.</summary>
public sealed record TrackedIssue(string Key, string Summary, string Description, string StatusName = "")
{
    public string UpdatedAt { get; init; } = string.Empty;
    public IReadOnlyList<string> Labels { get; init; } = [];
    internal IReadOnlyList<string> BlockerManagedLabels { get; init; } = [];
    internal IReadOnlyList<JiraBlocker> Blockers { get; init; } = [];
    public string? ParentKey { get; init; }
    public string IssueTypeName { get; init; } = string.Empty;
    /// <summary>UTC time the task entered its current step; null for rows not yet backfilled.</summary>
    public DateTime? StepEnteredAt { get; init; }
    public string ProjectKey => TaskKeys.ProjectOf(Key);

    internal static TrackedIssue From(WorkTask task) =>
        new(task.Key, task.Title, task.Description, task.StepKey)
        {
            UpdatedAt = task.Updated.ToString("O"),
            Labels = task.Flags,
            BlockerManagedLabels = task.BlockerManagedFlags,
            Blockers = task.Blockers.Select(blocker =>
                new JiraBlocker(blocker.Key, blocker.StepKey, blocker.Category)).ToArray(),
            ParentKey = task.IsSubTask ? task.ParentKey : null,
            IssueTypeName = task.IssueType,
            StepEnteredAt = task.StepEnteredAt
        };
}

/// <summary>
/// Task operations of the Review and ScrumMaster capabilities. "Labels" are task flags and "status" is the flow step
/// key; both live in the database (<see cref="ITaskStore"/>), never in Jira.
/// </summary>
public interface ITaskTracker
{
    Task<IReadOnlyList<TrackedIssue>> SearchAsync(TaskQuery query, CancellationToken cancellationToken);
    Task<TrackedIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken);
    Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task AddBlockerLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task RemoveBlockerLabelAsync(string issueKey, string label, CancellationToken cancellationToken);
    Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken);
    Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken);
}

/// <summary><see cref="ITaskTracker"/> over the task store.</summary>
public sealed class DbTaskTracker(ITaskStore store, string author = DbTaskTracker.DefaultAuthor) : ITaskTracker
{
    public const string DefaultAuthor = "aiAgent";

    public Task<IReadOnlyList<TrackedIssue>> SearchAsync(TaskQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TrackedIssue>>(store.Search(query).Select(TrackedIssue.From).ToList());

    public Task<TrackedIssue> GetIssueAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult(TrackedIssue.From(Require(store, issueKey)));

    public Task<IReadOnlyList<string>> GetCommentsAsync(string issueKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>(store.GetComments(issueKey).Select(comment => comment.Body).ToList());

    public Task AddLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        store.AddFlag(issueKey, label);
        return Task.CompletedTask;
    }

    public Task RemoveLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        store.RemoveFlag(issueKey, label);
        return Task.CompletedTask;
    }

    public Task AddBlockerLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        store.AddBlockerFlag(issueKey, label);
        return Task.CompletedTask;
    }

    public Task RemoveBlockerLabelAsync(string issueKey, string label, CancellationToken cancellationToken)
    {
        store.RemoveBlockerFlag(issueKey, label);
        return Task.CompletedTask;
    }

    public Task AddCommentAsync(string issueKey, string text, CancellationToken cancellationToken)
    {
        // Comments carry the name of the agent that writes them (the running agent's log scope), else the default.
        store.AddComment(issueKey, AgentLog.Current is { Length: > 0 } name ? name : author, text, TaskCommentAuthor.Agent);
        return Task.CompletedTask;
    }

    public Task TransitionToAsync(string issueKey, string statusName, CancellationToken cancellationToken)
    {
        store.MoveTo(issueKey, statusName);
        return Task.CompletedTask;
    }

    internal static WorkTask Require(ITaskStore store, string issueKey) =>
        store.Find(issueKey) ?? throw new KeyNotFoundException($"Task {issueKey} does not exist.");
}
