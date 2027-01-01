using System.Security.Claims;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record TaskCommentRequest(string? Text, long? ReplyToId = null, string? Mode = null);

public sealed record TaskEditRequest(string? Summary, string? Description);

public sealed record TaskMoveRequest(string? Step);

/// <summary>Optional body of approve and approve-plan: <c>mode</c> is "run" (default) or "queue".</summary>
public sealed record TaskApprovalRequest(string? Mode);

public sealed record ApprovalLabels(
    string ApprovalLabel,
    string ApprovedLabel,
    string MergeRequestedLabel = WorkflowApprovalLabelSource.DefaultMergeRequestedLabel,
    string ReadyToMergeLabel = WorkflowApprovalLabelSource.DefaultReadyToMergeLabel,
    string FailureLabel = WorkflowApprovalLabelSource.DefaultFailureLabel,
    string NeedsCloserLookLabel = WorkflowApprovalLabelSource.DefaultNeedsCloserLookLabel,
    string ClarificationLabel = WorkflowApprovalLabelSource.DefaultClarificationLabel);

public interface IApprovalLabelSource
{
    ApprovalLabels Get();
}

// Reads workflow_labels for the aiagent; missing keys fall back to the agent's defaults. The values are flag keys.
public sealed class WorkflowApprovalLabelSource(WorkflowLabelRepository repository) : IApprovalLabelSource
{
    public const string DefaultApprovalLabel = "aiagent-awaiting-approval";
    public const string DefaultApprovedLabel = "aiagent-approved";
    public const string DefaultMergeRequestedLabel = "aiagent-merge-requested";
    public const string DefaultReadyToMergeLabel = "aiagent-ready-to-merge";
    public const string DefaultFailureLabel = "aiagent-failed";
    public const string DefaultNeedsCloserLookLabel = "aiagent-needs-closer-look";
    public const string DefaultClarificationLabel = "aiagent-needs-clarification";

    public ApprovalLabels Get()
    {
        var labels = repository.Load("aiagent");
        return new ApprovalLabels(
            Pick(labels, "ApprovalLabel", DefaultApprovalLabel),
            Pick(labels, "ApprovedLabel", DefaultApprovedLabel),
            Pick(labels, "MergeRequestedLabel", DefaultMergeRequestedLabel),
            DefaultReadyToMergeLabel,
            Pick(labels, "FailureLabel", DefaultFailureLabel),
            DefaultNeedsCloserLookLabel,
            Pick(labels, "ClarificationLabel", DefaultClarificationLabel));
    }

    private static string Pick(WorkflowLabels labels, string key, string fallback)
    {
        try
        {
            return labels.Get(key);
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }
}

/// <summary>
/// Human actions on a task. Every action changes the task in the database (flow step, flags, comments); the Jira mirror
/// copies the result to Jira when Jira is configured. Reads are public, writes require a login. Only tasks of the
/// configured projects are accepted.
/// </summary>
public static class TaskActionEndpoints
{
    public const int MaxCommentLength = 10000;
    public const int MaxSummaryLength = 255;
    public const int MaxDescriptionLength = 32767;
    public const int HistoryCount = 3;
    public const string WontFixLabel = "aiagent-wontfix";
    public const string DashboardAuthor = "AI Dashboard";

    public const string RetryCommentText =
        "Retry requested from the AI Dashboard. All flags were cleared. The next pickup starts fresh: a new branch is " +
        "created from the parent task's integration branch (for sub-tasks) or from the default branch. Branches and " +
        "pull requests from earlier attempts are not reused and can be closed or deleted.";

    public const string WontFixCommentText = "Closed as Won't Fix from the AI Dashboard.";
    public const string CloseCommentText = "Closed from the AI Dashboard.";
    public const string ApproveCommentText = "Approved from the AI Dashboard.";
    public const string MergeCommentText = "Merge requested from the AI Dashboard.";
    public const string StartCommentText = "Started from the AI Dashboard.";

    /// <summary>Flag that asks the Tech lead agent to run the create_tasks triage from the discussion so far.</summary>
    public const string CreateTasksFlag = "aiagent-create-tasks";

    public const string CreateTasksCommentText =
        "Create AI tasks requested from the AI Dashboard. The Tech lead creates the tasks from the discussion so far.";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/tasks/config", Config);
        app.MapGet("/api/tasks/{key}/comments", GetComments);
        app.MapGet("/api/tasks/{key}/conversation", GetConversation);
        app.MapGet("/api/tasks/{key}/approval-conflicts", GetApprovalConflicts);
        app.MapPost("/api/tasks/{key}/comments", AddComment).RequireAuthorization();
        app.MapPut("/api/tasks/{key}", Edit).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/move", Move).RequireAuthorization();
        app.MapPut("/api/tasks/{key}/flags/{flag}", AddFlag).RequireAuthorization();
        app.MapDelete("/api/tasks/{key}/flags/{flag}", RemoveFlag).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/approve", Approve).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/merge", Merge).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/retry", Retry).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/wontfix", WontFix).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/close", Close).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/start-anyway", StartAnyway).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/start", Start).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/create-tasks", CreateTasks).RequireAuthorization();
        app.MapPost("/api/tasks/{key}/approve-plan", ApprovePlan).RequireAuthorization();
    }

    // Valid projects come from the agents' projects; projectKey is the first one (default for new tasks).
    public static IResult Config(
        AiDashboard.Agents.IAgentDefinitionRepository repository, IApprovalLabelSource labelSource, ITaskStore store,
        IntegrationSettings settings) =>
        Guard("TaskConfig", () =>
        {
            var keys = repository.ListProjectKeys();
            var labels = labelSource.Get();
            return Results.Ok(new
            {
                projectKey = keys.FirstOrDefault(),
                projectKeys = keys,
                approvalLabel = labels.ApprovalLabel,
                approvedLabel = labels.ApprovedLabel,
                mergeRequestedLabel = labels.MergeRequestedLabel,
                readyToMergeLabel = labels.ReadyToMergeLabel,
                failureLabel = labels.FailureLabel,
                needsCloserLookLabel = labels.NeedsCloserLookLabel,
                // Set by the Review agent when it gives up on a review comment (also on the parent task).
                reviewStuckLabel = TaskWaiting.ReviewStuckFlag,
                clarificationLabel = labels.ClarificationLabel,
                steps = store.GetSteps().Select(step => new { key = step.Key, name = step.Name, category = step.Category.ToString() }),
                flags = store.GetFlags().Select(flag => new { key = flag.Key, name = flag.Name }),
                // Base URL of the Jira site for issue links; null when Jira is not configured. Never credentials.
                jiraBaseUrl = settings.Jira.PublicBaseUrl
            });
        });

    public static Task<IResult> GetComments(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskComments", tasks, key, cancellationToken, task =>
            Results.Ok(store.GetComments(task.Key, HistoryCount)
                .Select(comment => new
                {
                    author = comment.Author,
                    created = new DateTimeOffset(DateTime.SpecifyKind(comment.Created, DateTimeKind.Utc)),
                    body = comment.Body
                })));

    /// <summary>
    /// The whole conversation of a task, oldest first: <c>[{ id, author, authorType (Agent, User, System), created, body,
    /// replyToId }]</c>.
    /// </summary>
    public static Task<IResult> GetConversation(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskConversation", tasks, key, cancellationToken, task =>
            Results.Ok(store.GetComments(task.Key).Select(ToDto)));

    private static object ToDto(TaskComment comment) => new
    {
        id = comment.Id,
        author = comment.Author,
        authorType = comment.AuthorType.ToString(),
        created = new DateTimeOffset(DateTime.SpecifyKind(comment.Created, DateTimeKind.Utc)),
        body = comment.Body,
        replyToId = comment.ReplyToId
    };

    public static string? ValidateComment(string key, TaskCommentRequest? request)
    {
        if (!TaskKeys.IsValid(key))
        {
            return "key must be a valid task key.";
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Text) || request.Text.Trim().Length > MaxCommentLength)
        {
            return $"text is required and must be at most {MaxCommentLength} characters.";
        }

        return NormalizeMode(request.Mode) is null
            ? $"mode must be '{QuickTaskMode}' or '{TechDiscussionMode}'."
            : null;
    }

    public const string QuickTaskMode = "quick_task";
    public const string TechDiscussionMode = "tech_discussion";

    /// <summary>Flag that tells the Tech lead agent a user comment awaits its reply. The mode is not stored on the comment.</summary>
    public const string TechDiscussionFlag = SparringFlags.TechDiscussion;

    public const string ApprovePlanCommentText =
        "Plan approved from the AI Dashboard. The Tech lead creates the sub-tasks from the discussion.";

    // Missing mode defaults to quick_task; returns null for an unknown value. The dashboard composer sends the hyphenated
    // values (quick-task / tech-discussion), which are accepted as aliases of the underscore wire values.
    private static string? NormalizeMode(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? QuickTaskMode
        : mode.Trim().ToLowerInvariant().Replace('-', '_') is var m && (m == QuickTaskMode || m == TechDiscussionMode) ? m
        : null;

    /// <summary>
    /// Adds a comment of the logged-in user, optionally as a reply to another comment of the task. When the task waits
    /// for clarification (clarification flag), the comment is the answer: the flag is removed so the agent plans the
    /// task again with the conversation (<c>resumed: true</c>). On a sparring task every comment is a tech discussion
    /// comment and withdraws the "no more questions" state until the Tech lead has answered it.
    /// </summary>
    public static Task<IResult> AddComment(
        ITaskStore store, IActiveAiTaskService tasks, IApprovalLabelSource labelSource, ClaimsPrincipal user, string key,
        TaskCommentRequest? request, CancellationToken cancellationToken)
    {
        var error = ValidateComment(key, request);
        return error is not null
            ? Task.FromResult(Results.BadRequest(new { error }))
            : WithTaskAsync("TaskComments", tasks, key, cancellationToken, task =>
            {
                if (request!.ReplyToId is { } replyTo && store.GetComments(task.Key).All(comment => comment.Id != replyTo))
                {
                    return Results.BadRequest(new { error = "replyToId must be a comment of this task." });
                }

                var sparring = Has(task, SparringFlags.Sparring);
                var id = sparring
                    ? store.AddSparringComment(task.Key, Author(user), request.Text!.Trim(), request.ReplyToId)
                    : store.AddComment(task.Key, Author(user), request.Text!.Trim(), TaskCommentAuthor.User, request.ReplyToId);
                if (id is null)
                {
                    return Results.Conflict(new { error = "An approved sparring plan cannot accept new comments." });
                }
                var mode = sparring ? TechDiscussionMode : NormalizeMode(request.Mode)!;
                var resumed = false;
                if (mode == TechDiscussionMode)
                {
                    // Only the comment and the flag: the flow step and the clarification flag stay untouched.
                    if (!sparring) store.AddFlag(task.Key, TechDiscussionFlag);
                }
                else
                {
                    var clarification = labelSource.Get().ClarificationLabel;
                    resumed = Has(task, clarification) && store.RemoveFlag(task.Key, clarification);
                }

                var comment = store.GetComments(task.Key, 1).FirstOrDefault(c => c.Id == id);
                return Results.Created($"/api/tasks/{task.Key}/conversation", new
                {
                    key = task.Key,
                    id,
                    resumed,
                    mode,
                    comment = comment is null ? null : ToDto(comment)
                });
            });
    }

    public static string? ValidateEdit(string key, TaskEditRequest? request)
    {
        if (!TaskKeys.IsValid(key))
        {
            return "key must be a valid task key.";
        }

        var summary = request?.Summary?.Trim();
        if (string.IsNullOrEmpty(summary) || summary.Length > MaxSummaryLength ||
            summary.Contains('\n') || summary.Contains('\r'))
        {
            return $"summary is required, must be a single line and at most {MaxSummaryLength} characters.";
        }

        return (request!.Description?.Trim().Length ?? 0) > MaxDescriptionLength
            ? $"description must be at most {MaxDescriptionLength} characters."
            : null;
    }

    public static Task<IResult> Edit(
        ITaskStore store, IActiveAiTaskService tasks, string key, TaskEditRequest? request,
        CancellationToken cancellationToken)
    {
        var error = ValidateEdit(key, request);
        return error is not null
            ? Task.FromResult(Results.BadRequest(new { error }))
            : WithTaskAsync("TaskEdit", tasks, key, cancellationToken, task =>
            {
                store.Update(task.Key, request!.Summary!.Trim(), request.Description?.Trim() ?? string.Empty);
                return Results.Ok(new { key = task.Key });
            });
    }

    /// <summary>Moves a task to any flow step (by key or name), for example to send it back or forward by hand.</summary>
    public static Task<IResult> Move(
        ITaskStore store, IActiveAiTaskService tasks, ClaimsPrincipal user, string key, TaskMoveRequest? request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request?.Step))
        {
            return Task.FromResult(Results.BadRequest(new { error = "step is required." }));
        }

        return WithTaskAsync("TaskMove", tasks, key, cancellationToken, task =>
        {
            var step = store.GetSteps().FirstOrDefault(candidate =>
                string.Equals(candidate.Key, request.Step.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.Name, request.Step.Trim(), StringComparison.OrdinalIgnoreCase));
            if (step is null)
            {
                return Results.BadRequest(new { error = "step must be one of the flow steps." });
            }

            if (step.Key != task.StatusKey)
            {
                store.MoveTo(task.Key, step.Key);
                store.AddComment(task.Key, Author(user), $"Moved from {task.Status} to {step.Name} in the AI Dashboard.",
                    TaskCommentAuthor.System);
            }

            return Results.Ok(new { key = task.Key, step = step.Key, name = step.Name });
        });
    }

    public static Task<IResult> AddFlag(
        ITaskStore store, IActiveAiTaskService tasks, string key, string flag, CancellationToken cancellationToken) =>
        !TaskKeys.IsValidFlagKey(flag)
            ? Task.FromResult(Results.BadRequest(new { error = "flag must be a valid flag key." }))
            : WithTaskAsync("TaskFlags", tasks, key, cancellationToken, task =>
            {
                store.AddFlag(task.Key, flag);
                return Results.Ok(new { key = task.Key, flag });
            });

    public static Task<IResult> RemoveFlag(
        ITaskStore store, IActiveAiTaskService tasks, string key, string flag, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskFlags", tasks, key, cancellationToken, task =>
        {
            store.RemoveFlag(task.Key, flag);
            return Results.Ok(new { key = task.Key, flag });
        });

    public static Task<IResult> Approve(
        ITaskStore store, IActiveAiTaskService tasks, IApprovalLabelSource labelSource, string key,
        CancellationToken cancellationToken, TaskApprovalRequest? request = null) =>
        WithTaskAsync("TaskApproval", tasks, key, cancellationToken, task =>
        {
            if (!TryParseMode(request, out var queue))
            {
                return InvalidMode();
            }

            var labels = labelSource.Get();
            if (!Has(task, labels.ApprovalLabel))
            {
                return Results.Conflict(new { error = "The task is not awaiting approval." });
            }

            var queued = queue ? QueueBehindRunning(store, task, Author(null)) : QueueResult.None;

            // AddFlag is idempotent but AddComment is not: only comment on the absent -> present transition.
            var commentAdded = !Has(task, labels.ApprovedLabel);
            store.AddFlag(task.Key, labels.ApprovedLabel);
            if (commentAdded)
            {
                store.AddComment(task.Key, DashboardAuthor, ApproveCommentText, TaskCommentAuthor.System);
            }

            return Results.Ok(new
            {
                key = task.Key, label = labels.ApprovedLabel, commentAdded,
                mode = queue ? QueueMode : RunMode, queuedBehind = queued.Linked, skipped = queued.Skipped
            });
        });

    // Requests the merge of a ready pull request; the agent performs the merge when it sees the flag.
    public static Task<IResult> Merge(
        ITaskStore store, IActiveAiTaskService tasks, IApprovalLabelSource labelSource, string key,
        CancellationToken cancellationToken) =>
        WithTaskAsync("TaskMerge", tasks, key, cancellationToken, task =>
        {
            var labels = labelSource.Get();
            if (!Has(task, labels.ReadyToMergeLabel) || Has(task, labels.FailureLabel))
            {
                return Results.Conflict(new { error = "The task is not ready to merge." });
            }

            // AddFlag is idempotent but AddComment is not: only comment on the absent -> present transition.
            var commentAdded = !Has(task, labels.MergeRequestedLabel);
            store.AddFlag(task.Key, labels.MergeRequestedLabel);
            if (commentAdded)
            {
                store.AddComment(task.Key, DashboardAuthor, MergeCommentText, TaskCommentAuthor.System);
            }

            return Results.Ok(new { key = task.Key, label = labels.MergeRequestedLabel, commentAdded });
        });

    // Retries a failed task by clearing all of its flags.
    public static Task<IResult> Retry(
        ITaskStore store, IActiveAiTaskService tasks, IApprovalLabelSource labelSource, string key,
        CancellationToken cancellationToken) =>
        WithTaskAsync("TaskRetry", tasks, key, cancellationToken, task =>
        {
            if (!Has(task, labelSource.Get().FailureLabel))
            {
                return Results.Conflict(new { error = "The task has not failed." });
            }

            store.ClearFlags(task.Key);
            store.AddComment(task.Key, DashboardAuthor, RetryCommentText, TaskCommentAuthor.System);
            return Results.Ok(new { key = task.Key, commentAdded = true });
        });

    // Closes a task as "won't fix": adds the wontfix flag, then moves it to Done.
    public static Task<IResult> WontFix(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskWontFix", tasks, key, cancellationToken, task =>
        {
            store.AddFlag(task.Key, WontFixLabel);
            store.MoveTo(task.Key, TaskFlowSteps.Done);
            store.AddComment(task.Key, DashboardAuthor, WontFixCommentText, TaskCommentAuthor.System);
            return Results.Ok(new { key = task.Key, commentAdded = true });
        });

    // Closes a failed task: moves it to Done without the wontfix flag.
    public static Task<IResult> Close(
        ITaskStore store, IActiveAiTaskService tasks, IApprovalLabelSource labelSource, string key,
        CancellationToken cancellationToken) =>
        WithTaskAsync("TaskClose", tasks, key, cancellationToken, task =>
        {
            if (!Has(task, labelSource.Get().FailureLabel))
            {
                return Results.Conflict(new { error = "The task has not failed." });
            }

            store.MoveTo(task.Key, TaskFlowSteps.Done);
            store.AddComment(task.Key, DashboardAuthor, CloseCommentText, TaskCommentAuthor.System);
            return Results.Ok(new { key = task.Key, commentAdded = true });
        });

    // Starts a Backlog task: moves it to Selected for Development.
    public static Task<IResult> StartAnyway(
        ITaskStore store, IActiveAiTaskService tasks, ClaimsPrincipal user, string key,
        CancellationToken cancellationToken) =>
        WithTaskAsync("TaskStartAnyway", tasks, key, cancellationToken, task =>
        {
            var current = store.Find(task.Key);
            if (current is null || ActiveAiTaskService.OpenBlockerKeys(current, TaskLinkOrigins.Queue).Count == 0)
            {
                return Results.Conflict(new { error = "The task is not queued." });
            }

            var removed = store.RemoveQueueLinks(task.Key);
            store.AddComment(task.Key, Author(user),
                $"Started anyway from the AI Dashboard. Removed the queue on {string.Join(", ", removed)}.",
                TaskCommentAuthor.System);
            return Results.Ok(new
            {
                key = task.Key, removed,
                stillBlockedBy = ActiveAiTaskService.OpenBlockerKeys(current, TaskLinkOrigins.Manual)
            });
        });

    public static Task<IResult> Start(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskStart", tasks, key, cancellationToken, task =>
        {
            if (task.StatusKey != TaskFlowSteps.Backlog)
            {
                return Results.Conflict(new { error = "The task is not in Backlog." });
            }

            store.MoveTo(task.Key, TaskFlowSteps.Selected);
            store.AddComment(task.Key, DashboardAuthor, StartCommentText, TaskCommentAuthor.System);
            return Results.Ok(new { key = task.Key, commentAdded = true });
        });

    // Manual trigger of the create_tasks triage from the tech discussion. Never automatic. A second request while the
    // flag is still set is rejected, so a double click creates one request and one comment.
    // The request comment is a User entry so the latest conversation entry is a user comment and the planner does not skip the task.
    public static Task<IResult> CreateTasks(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskCreateTasks", tasks, key, cancellationToken, task =>
        {
            if (Has(task, CreateTasksFlag))
            {
                return Results.Conflict(new { error = "Creating the tasks was already requested." });
            }

            if (!store.GetComments(task.Key).Any(comment => comment.AuthorType == TaskCommentAuthor.User))
            {
                return Results.Conflict(new { error = "There is no discussion to create tasks from yet." });
            }

            // AddFlag returns false when a concurrent request already set the flag: reject the losing request.
            if (!store.AddFlag(task.Key, CreateTasksFlag))
            {
                return Results.Conflict(new { error = "Creating the tasks was already requested." });
            }

            store.AddComment(task.Key, DashboardAuthor, CreateTasksCommentText, TaskCommentAuthor.User);
            return Results.Ok(new { key = task.Key, flag = CreateTasksFlag, commentAdded = true });
        });

    /// <summary>
    /// Approves the plan of a sparring task once the Tech lead has no more questions (ready flag). The task moves to
    /// Selected and gets the approved flag; Planning then creates the sub-tasks. A second approval is rejected.
    /// </summary>
    public static Task<IResult> ApprovePlan(
        ITaskStore store, IActiveAiTaskService tasks, ClaimsPrincipal user, string key, CancellationToken cancellationToken,
        TaskApprovalRequest? request = null) =>
        WithTaskAsync("TaskApprovePlan", tasks, key, cancellationToken, task =>
        {
            if (!TryParseMode(request, out var queue))
            {
                return InvalidMode();
            }

            if (!Has(task, SparringFlags.Sparring))
            {
                return Results.Conflict(new { error = "Only a sparring task has a plan to approve." });
            }

            if (Has(task, SparringFlags.Approved))
            {
                return Results.Conflict(new { error = "The plan was already approved." });
            }

            if (!Has(task, SparringFlags.Ready) || Has(task, TechDiscussionFlag))
            {
                return Results.Conflict(new { error = "The Tech lead still has questions." });
            }

            var queued = queue ? QueueBehindRunning(store, task, Author(user)) : QueueResult.None;
            if (!store.ApproveSparringPlan(task.Key, Author(user), ApprovePlanCommentText))
            {
                // Links are not tracked per request: when a concurrent approval already won, the queue links now
                // belong to the winner, so only roll back when the task was not approved by someone else.
                var winnerApproved = store.Find(task.Key)?.Flags
                    .Contains(SparringFlags.Approved, StringComparer.OrdinalIgnoreCase) == true;
                if (queued.Linked.Count > 0 && !winnerApproved)
                {
                    store.RemoveQueueLinks(task.Key);
                }

                return Results.Conflict(new { error = "The plan is already approved or has open questions." });
            }

            return Results.Ok(new
            {
                key = task.Key, flag = SparringFlags.Approved, step = TaskFlowSteps.Selected,
                mode = queue ? QueueMode : RunMode, queuedBehind = queued.Linked, skipped = queued.Skipped
            });
        });

    public const string RunMode = "run";
    public const string QueueMode = "queue";

    /// <summary>The running tasks of the task's project (read-only), so the dialog can offer to queue behind them.</summary>
    public static Task<IResult> GetApprovalConflicts(
        ITaskStore store, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken) =>
        WithTaskAsync("TaskApprovalConflicts", tasks, key, cancellationToken, task =>
        {
            var steps = store.GetSteps();
            var running = store.GetRunningTasks(TaskKeys.ProjectOf(task.Key), task.Key).Select(other => new
            {
                key = other.Key,
                title = other.Title,
                step = other.StepKey,
                stepName = steps.FirstOrDefault(step => step.Key == other.StepKey)?.Name ?? other.StepKey
            });
            return Results.Ok(new { key = task.Key, running });
        });

    private sealed record QueueResult(IReadOnlyList<string> Linked, IReadOnlyList<string> Skipped)
    {
        public static readonly QueueResult None = new([], []);
    }

    // Missing body or null mode means run; anything else than run or queue is rejected.
    private static bool TryParseMode(TaskApprovalRequest? request, out bool queue)
    {
        queue = false;
        var mode = request?.Mode;
        if (mode is null || mode == RunMode)
        {
            return true;
        }

        queue = mode == QueueMode;
        return queue;
    }

    private static IResult InvalidMode() => Results.BadRequest(new { error = "mode must be run or queue." });

    // Recomputes the running tasks and links the task behind each one; a cycle makes Link return false (skipped).
    private static QueueResult QueueBehindRunning(ITaskStore store, ActiveAiTask task, string author)
    {
        var linked = new List<string>();
        var skipped = new List<string>();
        foreach (var running in store.GetRunningTasks(TaskKeys.ProjectOf(task.Key), task.Key))
        {
            (store.Link(running.Key, task.Key, TaskLinkOrigins.Queue) ? linked : skipped).Add(running.Key);
        }

        if (linked.Count == 0 && skipped.Count == 0)
        {
            return QueueResult.None;
        }

        var text = $"Queued behind {string.Join(", ", linked)} until they are done.";
        if (skipped.Count > 0)
        {
            text += $" Skipped (would create a cycle): {string.Join(", ", skipped)}.";
        }

        store.AddComment(task.Key, author, text, TaskCommentAuthor.System);
        return new QueueResult(linked, skipped);
    }

    private static bool Has(ActiveAiTask task, string flag) => task.Labels.Contains(flag, StringComparer.OrdinalIgnoreCase);

    private static string Author(ClaimsPrincipal? user) =>
        user?.Identity?.Name is { Length: > 0 } name ? name : DashboardAuthor;

    /// <summary>Validates the key, resolves the task within the configured projects and runs the action.</summary>
    private static async Task<IResult> WithTaskAsync(
        string source, IActiveAiTaskService tasks, string key, CancellationToken cancellationToken,
        Func<ActiveAiTask, IResult> action)
    {
        if (!TaskKeys.IsValid(key))
        {
            return Results.BadRequest(new { error = "key must be a valid task key." });
        }

        try
        {
            var task = await tasks.FindAsync(key, cancellationToken);
            return task is null ? Results.NotFound() : action(task);
        }
        catch (KeyNotFoundException)
        {
            return Results.NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, source, $"Task request failed ({ex.GetType().Name}).");
            return Results.Problem("Unable to update the task.", statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult Guard(string source, Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, source, $"Task request failed ({ex.GetType().Name}).");
            return Results.Problem("Unable to load the task configuration.", statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
