using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DFCommonLib.DataAccess;

namespace AiTeam.Tasks;

/// <summary>
/// Keys of the flow steps the agents rely on. The steps themselves (names, order, Jira status, automatic moves)
/// are rows in <c>task_flow_steps</c>; these keys are seeded as system steps and cannot be deleted.
/// </summary>
public static class TaskFlowSteps
{
    public const string Backlog = "Backlog";
    public const string ToDo = "ToDo";
    public const string Selected = "Selected";
    public const string InProgress = "InProgress";
    public const string CodeReview = "CodeReview";
    public const string InReview = "InReview";
    public const string Done = "Done";
}

/// <summary>
/// Flags of a sparring task: a task created from the dashboard to discuss a technical solution with the agent that has
/// the Planning capability until it has no more questions. A person then approves the plan and Planning creates fully
/// specified sub-tasks that go straight to the builder.
/// </summary>
public static class SparringFlags
{
    /// <summary>The task is a sparring task. Planning discusses it and never triages it the normal way.</summary>
    public const string Sparring = "aiagent-sparring";

    /// <summary>Planning has no more questions: the dashboard shows "Approve Plan". Removed when a person comments again.</summary>
    public const string Ready = "aiagent-sparring-ready";

    /// <summary>A person approved the plan: Planning creates the sub-tasks.</summary>
    public const string Approved = "aiagent-sparring-approved";

    /// <summary>A person's comment (or the new task itself) waits for the tech lead's reply.</summary>
    public const string TechDiscussion = "aiagent-tech-discussion";
}

/// <summary>
/// Whether a task waits for a person's input. Server-side equivalent of waitingForInput.js: the approval label, the
/// "needs a closer look" label, the "review stuck" label (the Review agent gave up on a review comment), or a sparring
/// task whose last comment is from the AI (sparring.awaitingUser): the task is waiting for the user, whether or not the
/// plan is ready to approve.
/// </summary>
public static class TaskWaiting
{
    public const string ApprovalFlag = "aiagent-awaiting-approval";
    public const string NeedsCloserLookFlag = "aiagent-needs-closer-look";
    public const string ReviewStuckFlag = "aiagent-review-stuck";

    public static bool IsWaiting(
        IEnumerable<string> flags, string approvalFlag = ApprovalFlag, bool isDone = false)
    {
        // A task in a Done flow step never waits for anybody, whatever flags or labels it still carries.
        if (isDone) return false;
        var set = new HashSet<string>(flags, StringComparer.OrdinalIgnoreCase);
        var awaitingUser = set.Contains(SparringFlags.Sparring) &&
                           !set.Contains(SparringFlags.TechDiscussion) && !set.Contains(SparringFlags.Approved);
        return set.Contains(approvalFlag) || set.Contains(NeedsCloserLookFlag) || set.Contains(ReviewStuckFlag) ||
               awaitingUser;
    }

    /// <summary>
    /// The new waiting_since: cleared when not waiting, kept when the task was already waiting (also a NULL of an
    /// existing row), and stamped with <paramref name="now"/> when the task starts waiting.
    /// </summary>
    public static DateTime? Next(bool wasWaiting, bool isWaiting, DateTime? current, DateTime now) =>
        !isWaiting ? null : wasWaiting ? current : current ?? now;
}

public static class TaskIssueTypes
{
    public const string Task = "Task";
    public const string SubTask = "Sub-task";
    public const string Epic = "Epic";

    public static bool IsValid(string? value) => value is Task or SubTask or Epic;
}

public enum TaskStepCategory
{
    ToDo,
    InProgress,
    Done
}

/// <summary>When the ScrumMaster moves a task out of a step on its own.</summary>
public enum TaskAutoAdvance
{
    /// <summary>The task has blockers and every blocker is in a Done step.</summary>
    BlockersDone,

    /// <summary>The task has tracked pull requests and every one of them is merged.</summary>
    PullRequestsMerged
}

public sealed record TaskFlowStep(
    string Key, string Name, string Description, int SortOrder, TaskStepCategory Category, bool IsInitial,
    bool IsSystem, string? JiraStatus, string? AutoAdvanceTo, TaskAutoAdvance? AutoAdvanceWhen);

public sealed record TaskFlag(string Key, string Name, string Description, bool IsSystem);

/// <summary>A task that blocks another task, with its current flow step and category.</summary>
public sealed record TaskBlocker(
    string Key, string StepKey, TaskStepCategory? Category = null, string Origin = TaskLinkOrigins.Manual);

/// <summary>Where a blocker link came from.</summary>
public static class TaskLinkOrigins
{
    public const string Manual = "manual";
    public const string Queue = "queue";

    public static bool IsValid(string? origin) => origin is Manual or Queue;
}

public sealed record WorkTask(
    long Id, string Key, string ProjectKey, string Title, string Description, string StepKey, string IssueType,
    string? ParentKey, int Priority, string? CorrelationId, string? JiraKey, string? JiraSyncedHash,
    DateTime Created, DateTime Updated)
{
    public IReadOnlyList<string> Flags { get; init; } = [];
    public IReadOnlyList<string> BlockerManagedFlags { get; init; } = [];
    public IReadOnlyList<TaskBlocker> Blockers { get; init; } = [];
    public bool JiraLabelsSynced { get; init; } = true;
    public DateTime? CompletedAt { get; init; }
    /// <summary>UTC time the task entered its current flow step; null for rows not yet backfilled.</summary>
    public DateTime? StepEnteredAt { get; init; }
    /// <summary>UTC time the task started waiting for a person (see <see cref="TaskWaiting"/>); null when it is not waiting.</summary>
    public DateTime? WaitingSince { get; init; }
    public bool IsSubTask => IssueType == TaskIssueTypes.SubTask;
}

/// <summary>Who wrote a comment: an AI agent, a person (dashboard user) or the system (automatic notes).</summary>
public enum TaskCommentAuthor
{
    Agent,
    User,
    System
}

/// <summary>
/// A comment of a task. Comments form the conversation between people and agents; <see cref="ReplyToId"/> is the
/// comment this one answers (same task), if any.
/// </summary>
public sealed record TaskComment(long Id, long TaskId, string Author, string Body, DateTime Created, bool JiraSynced)
{
    public TaskCommentAuthor AuthorType { get; init; } = TaskCommentAuthor.Agent;
    public long? ReplyToId { get; init; }
}

public sealed record NewWorkTask(
    string ProjectKey, string Title, string Description, string? StepKey = null,
    string IssueType = TaskIssueTypes.Task, string? ParentKey = null, string? CorrelationId = null, int Priority = 0);

public enum TaskOrder
{
    PriorityThenCreated,
    Created,
    UpdatedAscending,
    UpdatedDescending,
    CompletedDescending
}

/// <summary>Filter of <see cref="ITaskStore.Search"/>. Empty collections mean "no restriction".</summary>
public sealed record TaskQuery(IReadOnlyCollection<string> ProjectKeys)
{
    public IReadOnlyCollection<string> Steps { get; init; } = [];
    public IReadOnlyCollection<TaskStepCategory> Categories { get; init; } = [];
    public IReadOnlyCollection<TaskStepCategory> ExcludedCategories { get; init; } = [];
    public IReadOnlyCollection<string> RequiredFlags { get; init; } = [];
    public IReadOnlyCollection<string> ExcludedFlags { get; init; } = [];
    /// <summary>Excludes Jira-backed tasks until their existing issue labels have been imported into local flags.</summary>
    public bool RequireJiraLabelsSynced { get; init; }
    public bool ExcludeEpics { get; init; }
    public TaskOrder Order { get; init; } = TaskOrder.Created;
    public int? Limit { get; init; }

    public static TaskQuery ForProject(string projectKey) => new([projectKey]);
}

/// <summary>The task system of record: tasks, their flow step, flags, comments and "blocks" links.</summary>
public interface ITaskStore
{
    IReadOnlyList<TaskFlowStep> GetSteps();
    IReadOnlyList<TaskFlag> GetFlags();
    IReadOnlyList<WorkTask> Search(TaskQuery query);
    WorkTask? Find(string key);
    WorkTask? FindById(long id);
    WorkTask? FindByCorrelation(string projectKey, string correlationId);
    WorkTask Create(NewWorkTask task);
    /// <summary>Creates a task and its Jira link in the same transaction so the mirror never sees an unlinked import.</summary>
    WorkTask CreateLinkedToJira(NewWorkTask task, string jiraKey);
    bool Update(string key, string title, string description);
    bool Delete(string key);

    /// <summary>Moves the task to a step given by key or name. Throws when the step or task does not exist.</summary>
    string MoveTo(string key, string step);

    bool AddFlag(string key, string flag);
    bool RemoveFlag(string key, string flag);
    bool AddBlockerFlag(string key, string flag);
    bool RemoveBlockerFlag(string key, string flag);
    int ClearFlags(string key);
    /// <summary>Adds a comment and returns its id. <paramref name="replyToId"/> must be a comment of the same task.</summary>
    long AddComment(
        string key, string author, string body, TaskCommentAuthor authorType = TaskCommentAuthor.Agent,
        long? replyToId = null);
    long? AddSparringComment(string key, string author, string body, long? replyToId = null);
    bool ApproveSparringPlan(string key, string author, string body);
    IReadOnlyList<TaskComment> GetComments(string key, int? latest = null);
    /// <summary>Links a blocker to a task; returns false (and skips the insert) when that would create a cycle.</summary>
    bool Link(string blockerKey, string blockedKey, string origin = TaskLinkOrigins.Manual);

    /// <summary>Tasks of the project that are running: not Done and not in Backlog/ToDo, excluding the task, its descendants and ancestors.</summary>
    IReadOnlyList<WorkTask> GetRunningTasks(string projectKey, string excludeKey);

    /// <summary>Removes the queue-origin links to the task and returns the removed blocker keys, ordered.</summary>
    IReadOnlyList<string> RemoveQueueLinks(string blockedKey);

    IReadOnlyList<TaskComment> GetUnsyncedComments(long taskId);
    IReadOnlySet<long> TasksWithUnsyncedComments(IReadOnlyCollection<string> projectKeys);
    void MarkCommentSynced(long commentId);
    bool SetJiraKey(long taskId, string jiraKey);
    /// <summary>Links an existing Jira issue while keeping the task gated until its labels are reconciled.</summary>
    bool SetJiraKeyPendingLabelSync(long taskId, string jiraKey, string? jiraSyncedHash);
    void SetJiraSyncedHash(long taskId, string hash);
    /// <summary>Replaces local flags and sets the Jira sync hash and label-sync gate in one transaction.</summary>
    void ReconcileJiraFlagsAndSync(WorkTask expectedTask, IReadOnlyCollection<string> labels, string? jiraSyncedHash);

    void SaveStep(TaskFlowStep step);
    bool DeleteStep(string key);
    void SaveFlag(TaskFlag flag);
    bool DeleteFlag(string key);
}

public static partial class TaskKeys
{
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*-[0-9]+$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex StepKeyPattern();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,64}$")]
    private static partial Regex FlagKeyPattern();

    public static bool IsValid(string? key) => key is not null && KeyPattern().IsMatch(key);
    public static bool IsValidStepKey(string? key) => key is not null && StepKeyPattern().IsMatch(key);
    public static bool IsValidFlagKey(string? key) => key is not null && FlagKeyPattern().IsMatch(key);

    public static string ProjectOf(string key)
    {
        var dash = key.LastIndexOf('-');
        return dash > 0 ? key[..dash] : key;
    }
}

/// <summary>
/// Fingerprint of what the Jira mirror shows of a task, so it only writes to Jira after a change. Must match the
/// SHA2(CONCAT_WS(CHAR(31), ...)) the TaskTracker migration stores for tasks that were already in Jira.
/// </summary>
public static class TaskMirrorHash
{
    public static string Compute(WorkTask task, string? jiraStatus) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f',
            task.Title, task.Description, jiraStatus ?? string.Empty,
            string.Join(',', task.Flags.OrderBy(flag => flag, StringComparer.Ordinal))))));
}

public sealed class TaskStore(IDbConnectionFactory connectionFactory) : ITaskStore
{
    private const string Columns =
        "t.`id`, t.`task_key`, t.`project_key`, t.`title`, t.`description`, t.`flow_step`, t.`issue_type`, " +
        "p.`task_key`, t.`priority`, t.`correlation_id`, t.`jira_key`, t.`jira_synced_hash`, t.`created`, t.`updated`, " +
        "t.`jira_labels_synced`, t.`completed_at`, t.`waiting_since`, t.`step_entered_at`";

    private const string From =
        "FROM `agent_tasks` t LEFT JOIN `agent_tasks` p ON p.`id` = t.`parent_task_id`";

    private const string StepColumns =
        "`step_key`, `name`, `description`, `sort_order`, `category`, `is_initial`, `is_system`, `jira_status`, " +
        "`auto_advance_to`, `auto_advance_when`";

    public IReadOnlyList<TaskFlowStep> GetSteps()
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {StepColumns} FROM `task_flow_steps` ORDER BY `sort_order`, `step_key`");
        using var reader = command.ExecuteReader();
        var steps = new List<TaskFlowStep>();
        while (reader.Read())
        {
            steps.Add(new TaskFlowStep(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), Convert.ToInt32(reader.GetValue(3)),
                Enum.Parse<TaskStepCategory>(reader.GetString(4)), Convert.ToBoolean(reader.GetValue(5)),
                Convert.ToBoolean(reader.GetValue(6)), NullableString(reader, 7), NullableString(reader, 8),
                reader.IsDBNull(9) ? null : Enum.Parse<TaskAutoAdvance>(reader.GetString(9))));
        }

        return steps;
    }

    public IReadOnlyList<TaskFlag> GetFlags()
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `flag_key`, `name`, `description`, `is_system` FROM `task_flags` ORDER BY `flag_key`");
        using var reader = command.ExecuteReader();
        var flags = new List<TaskFlag>();
        while (reader.Read())
        {
            flags.Add(new TaskFlag(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), Convert.ToBoolean(reader.GetValue(3))));
        }

        return flags;
    }

    public IReadOnlyList<WorkTask> Search(TaskQuery query)
    {
        if (query.ProjectKeys.Count == 0)
        {
            return [];
        }

        BackfillSparringWaitingSince();
        var sql = new StringBuilder($"SELECT {Columns} {From} ");
        var parameters = new List<(string Name, object Value)>();
        sql.Append("WHERE t.`project_key` IN (").Append(AddList(parameters, "p", query.ProjectKeys)).Append(')');
        if (query.Steps.Count > 0)
        {
            sql.Append(" AND t.`flow_step` IN (").Append(AddList(parameters, "s", query.Steps)).Append(')');
        }

        if (query.Categories.Count > 0)
        {
            sql.Append(" AND t.`flow_step` IN (SELECT `step_key` FROM `task_flow_steps` WHERE `category` IN (")
                .Append(AddList(parameters, "c", query.Categories.Select(category => category.ToString()))).Append("))");
        }

        if (query.ExcludedCategories.Count > 0)
        {
            sql.Append(" AND t.`flow_step` NOT IN (SELECT `step_key` FROM `task_flow_steps` WHERE `category` IN (")
                .Append(AddList(parameters, "xc", query.ExcludedCategories.Select(category => category.ToString()))).Append("))");
        }

        if (query.ExcludeEpics)
        {
            sql.Append(" AND t.`issue_type` <> 'Epic'");
        }

        if (query.RequireJiraLabelsSynced)
        {
            sql.Append(" AND t.`jira_labels_synced` = TRUE");
        }

        var index = 0;
        foreach (var flag in query.RequiredFlags.Distinct(StringComparer.Ordinal))
        {
            var name = $"@rf{index++}";
            parameters.Add((name, flag));
            sql.Append($" AND EXISTS (SELECT 1 FROM `agent_task_flags` f WHERE f.`task_id` = t.`id` AND f.`flag_key` = {name})");
        }

        if (query.ExcludedFlags.Count > 0)
        {
            sql.Append(" AND NOT EXISTS (SELECT 1 FROM `agent_task_flags` f WHERE f.`task_id` = t.`id` AND f.`flag_key` IN (")
                .Append(AddList(parameters, "xf", query.ExcludedFlags.Distinct(StringComparer.Ordinal))).Append("))");
        }

        sql.Append(query.Order switch
        {
            TaskOrder.PriorityThenCreated => " ORDER BY t.`priority` DESC, t.`created` ASC, t.`id` ASC",
            TaskOrder.UpdatedAscending => " ORDER BY t.`updated` ASC, t.`id` ASC",
            TaskOrder.UpdatedDescending => " ORDER BY t.`updated` DESC, t.`task_key` ASC",
            TaskOrder.CompletedDescending => " ORDER BY t.`completed_at` DESC, t.`task_key` ASC",
            _ => " ORDER BY t.`created` ASC, t.`id` ASC"
        });
        if (query.Limit is { } limit)
        {
            sql.Append($" LIMIT {Math.Max(0, limit)}");
        }

        using var command = connectionFactory.CreateCommand(sql.ToString());
        foreach (var (name, value) in parameters)
        {
            command.AddParameter(name, value);
        }

        return Enrich(ReadTasks(command));
    }

    public WorkTask? Find(string key)
    {
        using var command = connectionFactory.CreateCommand($"SELECT {Columns} {From} WHERE t.`task_key` = @key");
        command.AddParameter("@key", key.Trim());
        return Enrich(ReadTasks(command)).FirstOrDefault();
    }

    public WorkTask? FindById(long id)
    {
        using var command = connectionFactory.CreateCommand($"SELECT {Columns} {From} WHERE t.`id` = @id");
        command.AddParameter("@id", id);
        return Enrich(ReadTasks(command)).FirstOrDefault();
    }

    public WorkTask? FindByCorrelation(string projectKey, string correlationId)
    {
        using var command = connectionFactory.CreateCommand(
            $"SELECT {Columns} {From} WHERE t.`project_key` = @project AND t.`correlation_id` = @correlation " +
            "ORDER BY t.`id` LIMIT 1");
        command.AddParameter("@project", projectKey.Trim());
        command.AddParameter("@correlation", correlationId);
        return Enrich(ReadTasks(command)).FirstOrDefault();
    }

    public WorkTask Create(NewWorkTask task) => CreateCore(task, null);

    public WorkTask CreateLinkedToJira(NewWorkTask task, string jiraKey)
    {
        if (string.IsNullOrWhiteSpace(jiraKey))
        {
            throw new InvalidOperationException("A Jira key is required to link a task.");
        }

        return CreateCore(task, jiraKey.Trim());
    }

    private WorkTask CreateCore(NewWorkTask task, string? jiraKey)
    {
        var projectKey = task.ProjectKey.Trim().ToUpperInvariant();
        if (!TaskKeys.IsValid($"{projectKey}-1"))
        {
            throw new InvalidOperationException($"'{task.ProjectKey}' is not a valid project key.");
        }

        if (!TaskIssueTypes.IsValid(task.IssueType))
        {
            throw new InvalidOperationException($"'{task.IssueType}' is not a valid issue type.");
        }

        long? parentId = null;
        if (task.ParentKey is { Length: > 0 } parentKey)
        {
            parentId = (Find(parentKey) ?? throw new KeyNotFoundException($"Parent task {parentKey} does not exist.")).Id;
        }

        // Resolve the configured initial step here (rather than in SQL) so it goes through the same ToDo check below.
        var step = task.StepKey is null
            ? GetSteps().FirstOrDefault(candidate => candidate.IsInitial)?.Key
            : ResolveStep(task.StepKey);
        // Locally created tasks never start in ToDo; they go to Backlog. Jira imports keep the Jira-matched step so the
        // stored state, the import response and the sync hash stay consistent with the Jira status.
        if (jiraKey is null && string.Equals(step, TaskFlowSteps.ToDo, StringComparison.OrdinalIgnoreCase))
        {
            step = TaskFlowSteps.Backlog;
        }

        var title = task.Title.Trim();
        var description = task.Description.Trim();
        string? jiraSyncedHash = null;
        if (jiraKey is not null)
        {
            var linkedStep = GetSteps().FirstOrDefault(candidate => candidate.Key == step)
                              ?? throw new InvalidOperationException("A Jira-linked task must have a valid flow step.");
            var taskForHash = new WorkTask(
                0, string.Empty, projectKey, title, description, linkedStep.Key, task.IssueType, null, task.Priority,
                task.CorrelationId, jiraKey, null, default, default);
            jiraSyncedHash = TaskMirrorHash.Compute(taskForHash, linkedStep.JiraStatus);
        }

        long id;
        // The counter row is bumped and read in one transaction: the row lock is held until COMMIT, so two concurrent
        // creates never get the same key.
        using (var command = connectionFactory.CreateCommand(
            """
            START TRANSACTION;
            INSERT INTO `task_key_counters` (`project_key`, `last_number`) VALUES (@project, 1)
                ON DUPLICATE KEY UPDATE `last_number` = `last_number` + 1;
            INSERT INTO `agent_tasks` (`task_key`, `project_key`, `title`, `description`, `status`, `flow_step`,
                `issue_type`, `parent_task_id`, `priority`, `correlation_id`, `jira_key`, `jira_synced_hash`,
                `jira_labels_synced`, `completed_at`, `step_entered_at`)
            SELECT CONCAT(@project, '-', c.`last_number`), @project, @title, @description, 'Created',
                COALESCE(@step, (SELECT `step_key` FROM `task_flow_steps` WHERE `is_initial` = TRUE
                    ORDER BY `sort_order` LIMIT 1), 'Selected'),
                @issue_type, @parent, @priority, @correlation, @jira, @jira_hash,
                CASE WHEN @jira IS NULL THEN TRUE ELSE FALSE END,
                CASE WHEN selected_step.`category` = 'Done' THEN CURRENT_TIMESTAMP ELSE NULL END,
                CURRENT_TIMESTAMP
            FROM `task_key_counters` c
            LEFT JOIN `task_flow_steps` selected_step
                ON selected_step.`step_key` = COALESCE(@step, (
                    SELECT `step_key` FROM `task_flow_steps` WHERE `is_initial` = TRUE
                    ORDER BY `sort_order` LIMIT 1
                ), 'Selected')
            WHERE c.`project_key` = @project;
            SELECT LAST_INSERT_ID();
            COMMIT;
            """))
        {
            command.AddParameter("@project", projectKey);
            command.AddParameter("@title", title);
            command.AddParameter("@description", description);
            command.AddParameter("@step", (object?)step ?? DBNull.Value);
            command.AddParameter("@issue_type", task.IssueType);
            command.AddParameter("@parent", (object?)parentId ?? DBNull.Value);
            command.AddParameter("@priority", task.Priority);
            command.AddParameter("@correlation", (object?)task.CorrelationId ?? DBNull.Value);
            command.AddParameter("@jira", (object?)jiraKey ?? DBNull.Value);
            command.AddParameter("@jira_hash", (object?)jiraSyncedHash ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            do
            {
                if (reader.FieldCount > 0 && reader.Read())
                {
                    break;
                }
            }
            while (reader.NextResult());

            id = Convert.ToInt64(reader.GetValue(0));
        }

        return FindById(id) ?? throw new InvalidOperationException("Could not read back the created task.");
    }

    public bool Update(string key, string title, string description)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_tasks` SET `title` = @title, `description` = @description WHERE `task_key` = @key");
        command.AddParameter("@title", title.Trim());
        command.AddParameter("@description", description.Trim());
        command.AddParameter("@key", key.Trim());
        return command.ExecuteNonQuery() > 0;
    }

    public bool Delete(string key)
    {
        using var command = connectionFactory.CreateCommand("DELETE FROM `agent_tasks` WHERE `task_key` = @key");
        command.AddParameter("@key", key.Trim());
        return command.ExecuteNonQuery() > 0;
    }

    public string MoveTo(string key, string step)
    {
        var stepKey = ResolveStep(step);
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        long taskId;
        using (var read = CreateTransactionCommand(
            "SELECT `id` FROM `agent_tasks` WHERE `task_key` = @key FOR UPDATE",
            connection, transaction, ("@key", key.Trim())))
        {
            var id = read.ExecuteScalar();
            if (id is null || id is DBNull)
            {
                throw new KeyNotFoundException($"Task {key} does not exist.");
            }
            taskId = Convert.ToInt64(id);
        }

        var approvalLabel = ReadApprovalLabel(connection, transaction);
        var moveFlags = ReadFlagsLocked(connection, transaction, taskId);
        using (var command = CreateTransactionCommand(
            """
            UPDATE `agent_tasks` t
            JOIN `task_flow_steps` target ON target.`step_key` = @step
            LEFT JOIN `task_flow_steps` source_step ON source_step.`step_key` = t.`flow_step`
            SET t.`step_entered_at` = CASE WHEN t.`step_entered_at` IS NULL OR source_step.`step_key` IS NULL OR source_step.`step_key` <> @step
                    THEN CURRENT_TIMESTAMP ELSE t.`step_entered_at` END,
                t.`flow_step` = @step, t.`updated` = CURRENT_TIMESTAMP,
                t.`completed_at` = CASE
                    WHEN target.`category` = 'Done' AND COALESCE(source_step.`category`, 'ToDo') <> 'Done'
                        THEN CURRENT_TIMESTAMP
                    WHEN target.`category` <> 'Done' THEN NULL
                    ELSE t.`completed_at`
                END
            WHERE t.`id` = @task
            """,
            connection, transaction, ("@step", stepKey), ("@task", taskId)))
        {
            command.ExecuteNonQuery();
        }

        // Entering a Done step always ends waiting, whatever flags remain (flags and labels stay untouched).
        var isWaiting = TaskWaiting.IsWaiting(
            moveFlags, approvalLabel, ReadIsDoneLocked(connection, transaction, taskId));
        if (!isWaiting)
        {
            using var waiting = CreateTransactionCommand(
                WaitingSinceSql(false, "`id` = @task"), connection, transaction, ("@task", taskId));
            waiting.ExecuteNonQuery();
        }

        transaction.Commit();
        return stepKey;
    }

    public bool AddFlag(string key, string flag) => AddFlagCore(key, flag, false);

    public long? AddSparringComment(string key, string author, string body, long? replyToId = null) =>
        UpdateSparring(key, author, body, replyToId, approve: false);

    public bool ApproveSparringPlan(string key, string author, string body) =>
        UpdateSparring(key, author, body, null, approve: true) is not null;

    private long? UpdateSparring(string key, string author, string body, long? replyToId, bool approve)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        long taskId;
        using (var read = CreateTransactionCommand(
            "SELECT `id` FROM `agent_tasks` WHERE `task_key` = @key FOR UPDATE",
            connection, transaction, ("@key", key.Trim())))
        {
            var id = read.ExecuteScalar();
            if (id is null || id is DBNull)
            {
                throw new KeyNotFoundException($"Task {key} does not exist.");
            }
            taskId = Convert.ToInt64(id);
        }

        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var read = CreateTransactionCommand(
            "SELECT `flag_key` FROM `agent_task_flags` WHERE `task_id` = @task FOR UPDATE",
            connection, transaction, ("@task", taskId)))
        using (var reader = read.ExecuteReader())
        {
            while (reader.Read()) flags.Add(reader.GetString(0));
        }

        if (!flags.Contains(SparringFlags.Sparring) || flags.Contains(SparringFlags.Approved) ||
            (approve && (!flags.Contains(SparringFlags.Ready) || flags.Contains(SparringFlags.TechDiscussion))))
        {
            transaction.Rollback();
            return null;
        }

        var flag = approve ? SparringFlags.Approved : SparringFlags.TechDiscussion;
        var approvalLabel = ReadApprovalLabel(connection, transaction);
        var wasWaiting = TaskWaiting.IsWaiting(flags, approvalLabel, ReadIsDoneLocked(connection, transaction, taskId));
        flags.Add(flag);
        if (!approve) flags.Remove(SparringFlags.Ready);
        using (var register = CreateTransactionCommand(
            "INSERT IGNORE INTO `task_flags` (`flag_key`, `name`, `description`) VALUES (@flag, @flag, '')",
            connection, transaction, ("@flag", flag)))
        {
            register.ExecuteNonQuery();
        }
        using (var add = CreateTransactionCommand(
            "INSERT INTO `agent_task_flags` (`task_id`, `flag_key`, `blocker_managed`) VALUES (@task, @flag, FALSE) " +
            "ON DUPLICATE KEY UPDATE `blocker_managed` = FALSE",
            connection, transaction, ("@task", taskId), ("@flag", flag)))
        {
            add.ExecuteNonQuery();
        }
        if (!approve)
        {
            using var remove = CreateTransactionCommand(
                "DELETE FROM `agent_task_flags` WHERE `task_id` = @task AND `flag_key` = @flag",
                connection, transaction, ("@task", taskId), ("@flag", SparringFlags.Ready));
            remove.ExecuteNonQuery();
        }

        using (var update = CreateTransactionCommand(
            approve
                ? """
                  UPDATE `agent_tasks` t
                  JOIN `task_flow_steps` target ON target.`step_key` = @step
                  LEFT JOIN `task_flow_steps` source_step ON source_step.`step_key` = t.`flow_step`
                  SET t.`step_entered_at` = CASE WHEN t.`step_entered_at` IS NULL OR source_step.`step_key` IS NULL OR source_step.`step_key` <> @step
                          THEN CURRENT_TIMESTAMP ELSE t.`step_entered_at` END,
                      t.`flow_step` = @step, t.`updated` = CURRENT_TIMESTAMP,
                      t.`completed_at` = CASE
                          WHEN target.`category` = 'Done' AND COALESCE(source_step.`category`, 'ToDo') <> 'Done'
                              THEN CURRENT_TIMESTAMP
                          WHEN target.`category` <> 'Done' THEN NULL
                          ELSE t.`completed_at`
                      END
                  WHERE t.`id` = @task
                  """
                : "UPDATE `agent_tasks` SET `updated` = CURRENT_TIMESTAMP WHERE `id` = @task",
            connection, transaction, ("@step", TaskFlowSteps.Selected), ("@task", taskId)))
        {
            if (update.ExecuteNonQuery() == 0 && approve)
            {
                using var step = CreateTransactionCommand(
                    "SELECT `step_key` FROM `task_flow_steps` WHERE `step_key` = @step",
                    connection, transaction, ("@step", TaskFlowSteps.Selected));
                if (step.ExecuteScalar() is null)
                {
                    throw new InvalidOperationException("The selected flow step does not exist.");
                }
            }
        }
        var isWaiting = TaskWaiting.IsWaiting(flags, approvalLabel, ReadIsDoneLocked(connection, transaction, taskId));
        if (!(isWaiting && wasWaiting))
        {
            using var waiting = CreateTransactionCommand(
                WaitingSinceSql(isWaiting, "`id` = @task"), connection, transaction,
                ("@task", taskId), ("@now", DateTime.UtcNow));
            waiting.ExecuteNonQuery();
        }
        using (var comment = CreateTransactionCommand(
            """
            INSERT INTO `agent_task_comments` (`task_id`, `author`, `body`, `author_type`, `reply_to_id`)
            SELECT @task, @author, @body, @type,
                (SELECT r.`id` FROM `agent_task_comments` r WHERE r.`id` = @reply AND r.`task_id` = @task)
            """,
            connection, transaction, ("@task", taskId), ("@author", author), ("@body", body),
            ("@type", (approve ? TaskCommentAuthor.System : TaskCommentAuthor.User).ToString()),
            ("@reply", (object?)replyToId ?? DBNull.Value)))
        {
            comment.ExecuteNonQuery();
        }
        long commentId;
        using (var id = CreateTransactionCommand("SELECT LAST_INSERT_ID()", connection, transaction))
        {
            commentId = Convert.ToInt64(id.ExecuteScalar());
        }
        transaction.Commit();
        return commentId;
    }

    public bool AddBlockerFlag(string key, string flag) => AddFlagCore(key, flag, true);

    private bool AddFlagCore(string key, string flag, bool blockerManaged)
    {
        flag = flag.Trim();
        if (!TaskKeys.IsValidFlagKey(flag))
        {
            throw new InvalidOperationException($"'{flag}' is not a valid flag key.");
        }

        var added = ChangeFlags(key, (connection, transaction, taskId) =>
        {
            // Flags used by code but missing in task_flags (for example a renamed workflow label) are registered so
            // the dashboard can list them; a human can give them a readable name later.
            using (var register = CreateTransactionCommand(
                "INSERT IGNORE INTO `task_flags` (`flag_key`, `name`, `description`) VALUES (@flag, @flag, '')",
                connection, transaction, ("@flag", flag)))
            {
                register.ExecuteNonQuery();
            }

            using var command = CreateTransactionCommand(
                blockerManaged
                    ? "INSERT IGNORE INTO `agent_task_flags` (`task_id`, `flag_key`, `blocker_managed`) VALUES (@task, @flag, TRUE)"
                    : "INSERT INTO `agent_task_flags` (`task_id`, `flag_key`, `blocker_managed`) VALUES (@task, @flag, FALSE) " +
                      "ON DUPLICATE KEY UPDATE `blocker_managed` = FALSE",
                connection, transaction, ("@task", taskId), ("@flag", flag));
            return command.ExecuteNonQuery();
        }) > 0;
        return added;
    }

    public bool RemoveFlag(string key, string flag) => RemoveFlagCore(key, flag, false);

    public bool RemoveBlockerFlag(string key, string flag) => RemoveFlagCore(key, flag, true);

    private bool RemoveFlagCore(string key, string flag, bool blockerManaged) =>
        ChangeFlags(key, (connection, transaction, taskId) =>
        {
            using var command = CreateTransactionCommand(
                "DELETE FROM `agent_task_flags` WHERE `task_id` = @task AND `flag_key` = @flag" +
                (blockerManaged ? " AND `blocker_managed` = TRUE" : ""),
                connection, transaction, ("@task", taskId), ("@flag", flag.Trim()));
            return command.ExecuteNonQuery();
        }) > 0;

    public int ClearFlags(string key) =>
        ChangeFlags(key, (connection, transaction, taskId) =>
        {
            using var command = CreateTransactionCommand(
                "DELETE FROM `agent_task_flags` WHERE `task_id` = @task",
                connection, transaction, ("@task", taskId));
            return command.ExecuteNonQuery();
        });

    /// <summary>
    /// Runs a flag mutation and the waiting_since transition in one transaction while the task and its flag rows are
    /// locked, so concurrent flag changes cannot interleave and leave a waiting task without a timestamp.
    /// </summary>
    private int ChangeFlags(string key, Func<IDbConnection, IDbTransaction, long, int> mutate)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        long taskId;
        using (var read = CreateTransactionCommand(
            "SELECT `id` FROM `agent_tasks` WHERE `task_key` = @key FOR UPDATE",
            connection, transaction, ("@key", key.Trim())))
        {
            var id = read.ExecuteScalar();
            if (id is null || id is DBNull)
            {
                throw new KeyNotFoundException($"Task {key} does not exist.");
            }
            taskId = Convert.ToInt64(id);
        }

        var approvalLabel = ReadApprovalLabel(connection, transaction);
        var previousFlags = ReadFlagsLocked(connection, transaction, taskId);
        var wasWaiting = TaskWaiting.IsWaiting(
            previousFlags, approvalLabel, ReadIsDoneLocked(connection, transaction, taskId));
        var wasWaitingBeforeSparringChange = WasWaitingBeforeSparringChange(previousFlags, approvalLabel);
        var changed = mutate(connection, transaction, taskId);
        if (changed > 0)
        {
            using (var touch = CreateTransactionCommand(
                "UPDATE `agent_tasks` SET `updated` = CURRENT_TIMESTAMP WHERE `id` = @task",
                connection, transaction, ("@task", taskId)))
            {
                touch.ExecuteNonQuery();
            }

            var isWaiting = TaskWaiting.IsWaiting(
                ReadFlagsLocked(connection, transaction, taskId), approvalLabel,
                ReadIsDoneLocked(connection, transaction, taskId));
            // Reconcile newly waiting sparring rows without changing older waiting rows whose timestamp is unknown.
            if (!(isWaiting && wasWaiting && wasWaitingBeforeSparringChange))
            {
                using var waiting = CreateTransactionCommand(
                    WaitingSinceSql(isWaiting, "`id` = @task"), connection, transaction,
                    ("@task", taskId), ("@now", DateTime.UtcNow));
                waiting.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return changed;
    }

    private static bool WasWaitingBeforeSparringChange(IEnumerable<string> flags, string approvalLabel)
    {
        var set = new HashSet<string>(flags, StringComparer.OrdinalIgnoreCase);
        return set.Contains(approvalLabel) || set.Contains(TaskWaiting.NeedsCloserLookFlag) ||
               set.Contains(TaskWaiting.ReviewStuckFlag) ||
               (set.Contains(SparringFlags.Sparring) && set.Contains(SparringFlags.Ready) &&
                !set.Contains(SparringFlags.TechDiscussion) && !set.Contains(SparringFlags.Approved));
    }

    /// <summary>The approval label configured in workflow_labels (it can be renamed), else the default.</summary>
    private static string ReadApprovalLabel(IDbConnection connection, IDbTransaction transaction)
    {
        using var read = CreateTransactionCommand(
            "SELECT `label_name` FROM `workflow_labels` WHERE `code_key` = 'ApprovalLabel' AND `agent_name` = 'aiagent' " +
            "LIMIT 1",
            connection, transaction);
        return read.ExecuteScalar() is string label && !string.IsNullOrWhiteSpace(label)
            ? label.Trim()
            : TaskWaiting.ApprovalFlag;
    }

    /// <summary>Whether the task's current flow step has category Done (only that category counts as done).</summary>
    private static bool ReadIsDoneLocked(IDbConnection connection, IDbTransaction transaction, long taskId)
    {
        using var read = CreateTransactionCommand(
            "SELECT s.`category` FROM `agent_tasks` t JOIN `task_flow_steps` s ON s.`step_key` = t.`flow_step` " +
            "WHERE t.`id` = @task",
            connection, transaction, ("@task", taskId));
        return read.ExecuteScalar() is string category &&
               string.Equals(category, nameof(TaskStepCategory.Done), StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ReadFlagsLocked(IDbConnection connection, IDbTransaction transaction, long taskId)
    {
        using var read = CreateTransactionCommand(
            "SELECT `flag_key` FROM `agent_task_flags` WHERE `task_id` = @task FOR UPDATE",
            connection, transaction, ("@task", taskId));
        using var reader = read.ExecuteReader();
        var flags = new List<string>();
        while (reader.Read()) flags.Add(reader.GetString(0));
        return flags;
    }

    public long AddComment(
        string key, string author, string body, TaskCommentAuthor authorType = TaskCommentAuthor.Agent,
        long? replyToId = null)
    {
        // The reply target must belong to the same task; otherwise the comment is stored without it.
        long id;
        using (var command = connectionFactory.CreateCommand(
            """
            INSERT INTO `agent_task_comments` (`task_id`, `author`, `body`, `author_type`, `reply_to_id`)
            SELECT t.`id`, @author, @body, @author_type,
                (SELECT r.`id` FROM `agent_task_comments` r WHERE r.`id` = @reply AND r.`task_id` = t.`id`)
            FROM `agent_tasks` t WHERE t.`task_key` = @key;
            SELECT IF(ROW_COUNT() = 1, LAST_INSERT_ID(), 0);
            """))
        {
            command.AddParameter("@author", author);
            command.AddParameter("@body", body);
            command.AddParameter("@author_type", authorType.ToString());
            command.AddParameter("@reply", (object?)replyToId ?? DBNull.Value);
            command.AddParameter("@key", key.Trim());
            using var reader = command.ExecuteReader();
            id = reader.Read() ? Convert.ToInt64(reader.GetValue(0)) : 0;
        }

        if (id == 0)
        {
            throw new KeyNotFoundException($"Task {key} does not exist.");
        }

        Touch(key);
        return id;
    }

    public IReadOnlyList<TaskComment> GetComments(string key, int? latest = null)
    {
        var limit = latest is { } count ? $" LIMIT {Math.Max(0, count)}" : string.Empty;
        using var command = connectionFactory.CreateCommand(
            $"""
            SELECT c.`id`, c.`task_id`, c.`author`, c.`body`, c.`created_at`, c.`jira_synced`, c.`author_type`,
                c.`reply_to_id`
            FROM `agent_task_comments` c JOIN `agent_tasks` t ON t.`id` = c.`task_id`
            WHERE t.`task_key` = @key
            ORDER BY c.`id` {(latest is null ? "ASC" : "DESC")}{limit}
            """);
        command.AddParameter("@key", key.Trim());
        return ReadComments(command);
    }

    public bool Link(string blockerKey, string blockedKey, string origin = TaskLinkOrigins.Manual)
    {
        if (!TaskLinkOrigins.IsValid(origin))
        {
            throw new ArgumentException($"Unknown link origin '{origin}'.", nameof(origin));
        }

        if (Find(blockerKey) is null || Find(blockedKey) is null)
        {
            throw new KeyNotFoundException($"Cannot link {blockerKey} to {blockedKey}: a task does not exist.");
        }

        if (string.Equals(blockerKey.Trim(), blockedKey.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // A named lock serializes the cycle check and the insert across all callers, so concurrent
        // Link(A, B) and Link(B, A) cannot both pass the check. Both statements run in autocommit
        // mode on this one connection, so each sees the latest committed links.
        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        const string lockName = "agent_task_links_write";
        using (var acquire = CreateTransactionCommand("SELECT GET_LOCK(@name, 30)", connection, null!, ("@name", lockName)))
        {
            var acquired = acquire.ExecuteScalar();
            if (acquired is null || acquired is DBNull || Convert.ToInt64(acquired) != 1)
            {
                throw new TimeoutException("Timed out waiting to link tasks.");
            }
        }

        try
        {
            if (ReachesBlocked(connection, blockerKey.Trim(), blockedKey.Trim()))
            {
                return false;
            }

            using var command = CreateTransactionCommand(
                """
                INSERT IGNORE INTO `agent_task_links` (`blocker_task_id`, `blocked_task_id`, `origin`)
                SELECT b.`id`, d.`id`, @origin FROM `agent_tasks` b JOIN `agent_tasks` d
                WHERE b.`task_key` = @blocker AND d.`task_key` = @blocked AND b.`id` <> d.`id`
                """,
                connection, null!,
                ("@blocker", blockerKey.Trim()), ("@blocked", blockedKey.Trim()), ("@origin", origin));
            if (command.ExecuteNonQuery() > 0 || origin != TaskLinkOrigins.Queue)
            {
                return true;
            }

            // The pair already existed; a queue link only counts if the existing link is queue-origin.
            using var existing = CreateTransactionCommand(
                """
                SELECT l.`origin` FROM `agent_task_links` l
                JOIN `agent_tasks` b ON b.`id` = l.`blocker_task_id`
                JOIN `agent_tasks` d ON d.`id` = l.`blocked_task_id`
                WHERE b.`task_key` = @blocker AND d.`task_key` = @blocked
                """,
                connection, null!,
                ("@blocker", blockerKey.Trim()), ("@blocked", blockedKey.Trim()));
            var existingOrigin = existing.ExecuteScalar();
            return existingOrigin is string existingValue && existingValue == TaskLinkOrigins.Queue;
        }
        finally
        {
            using var release = CreateTransactionCommand("SELECT RELEASE_LOCK(@name)", connection, null!, ("@name", lockName));
            release.ExecuteScalar();
        }
    }

    // Follows the blockers of blockerKey transitively; true when blockedKey is among them.
    private static bool ReachesBlocked(IDbConnection connection, string blockerKey, string blockedKey)
    {
        using var command = CreateTransactionCommand(
            """
            WITH RECURSIVE chain (`id`) AS (
                SELECT `id` FROM `agent_tasks` WHERE `task_key` = @blocker
                UNION
                SELECT l.`blocker_task_id` FROM `agent_task_links` l JOIN chain c ON l.`blocked_task_id` = c.`id`
            )
            SELECT COUNT(*) FROM chain c JOIN `agent_tasks` t ON t.`id` = c.`id` WHERE t.`task_key` = @blocked
            """,
            connection, null!, ("@blocker", blockerKey), ("@blocked", blockedKey));
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    public IReadOnlyList<WorkTask> GetRunningTasks(string projectKey, string excludeKey)
    {
        var exclude = Find(excludeKey);
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { excludeKey.Trim() };
        if (exclude is not null)
        {
            // Ancestors.
            var current = exclude;
            while (current.ParentKey is { } parentKey && excluded.Add(parentKey))
            {
                current = Find(parentKey);
                if (current is null)
                {
                    break;
                }
            }

            // Descendants.
            using var command = connectionFactory.CreateCommand(
                """
                WITH RECURSIVE sub (`id`) AS (
                    SELECT `id` FROM `agent_tasks` WHERE `task_key` = @key
                    UNION
                    SELECT t.`id` FROM `agent_tasks` t JOIN sub s ON t.`parent_task_id` = s.`id`
                )
                SELECT t.`task_key` FROM `agent_tasks` t JOIN sub s ON s.`id` = t.`id`
                """);
            command.AddParameter("@key", excludeKey.Trim());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                excluded.Add(reader.GetString(0));
            }
        }

        using var query = connectionFactory.CreateCommand(
            """
            SELECT t.`task_key` FROM `agent_tasks` t
            JOIN `task_flow_steps` s ON s.`step_key` = t.`flow_step`
            WHERE t.`project_key` = @project AND s.`category` <> 'Done'
              AND LOWER(s.`step_key`) NOT IN ('backlog', 'todo', 'to do')
              AND LOWER(s.`name`) NOT IN ('backlog', 'todo', 'to do')
            ORDER BY t.`task_key`
            """);
        query.AddParameter("@project", projectKey.Trim());
        var keys = new List<string>();
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
            {
                keys.Add(reader.GetString(0));
            }
        }

        return keys.Where(key => !excluded.Contains(key)).Select(key => Find(key)).OfType<WorkTask>().ToList();
    }

    public IReadOnlyList<string> RemoveQueueLinks(string blockedKey)
    {
        var keys = new List<string>();
        using (var select = connectionFactory.CreateCommand(
            """
            SELECT b.`task_key` FROM `agent_task_links` l
            JOIN `agent_tasks` b ON b.`id` = l.`blocker_task_id`
            JOIN `agent_tasks` d ON d.`id` = l.`blocked_task_id`
            WHERE d.`task_key` = @blocked AND l.`origin` = 'queue' ORDER BY b.`task_key`
            """))
        {
            select.AddParameter("@blocked", blockedKey.Trim());
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                keys.Add(reader.GetString(0));
            }
        }

        if (keys.Count == 0)
        {
            return keys;
        }

        using var delete = connectionFactory.CreateCommand(
            """
            DELETE l FROM `agent_task_links` l JOIN `agent_tasks` d ON d.`id` = l.`blocked_task_id`
            WHERE d.`task_key` = @blocked AND l.`origin` = 'queue'
            """);
        delete.AddParameter("@blocked", blockedKey.Trim());
        delete.ExecuteNonQuery();
        return keys;
    }

    public IReadOnlyList<TaskComment> GetUnsyncedComments(long taskId)
    {
        using var command = connectionFactory.CreateCommand(
            """
            SELECT `id`, `task_id`, `author`, `body`, `created_at`, `jira_synced`, `author_type`, `reply_to_id`
            FROM `agent_task_comments` WHERE `task_id` = @id AND `jira_synced` = FALSE ORDER BY `id`
            """);
        command.AddParameter("@id", taskId);
        return ReadComments(command);
    }

    public IReadOnlySet<long> TasksWithUnsyncedComments(IReadOnlyCollection<string> projectKeys)
    {
        var ids = new HashSet<long>();
        if (projectKeys.Count == 0)
        {
            return ids;
        }

        var parameters = new List<(string Name, object Value)>();
        using var command = connectionFactory.CreateCommand(
            $"""
            SELECT DISTINCT c.`task_id` FROM `agent_task_comments` c JOIN `agent_tasks` t ON t.`id` = c.`task_id`
            WHERE c.`jira_synced` = FALSE AND t.`project_key` IN ({AddList(parameters, "p", projectKeys)})
            """);
        foreach (var (name, value) in parameters)
        {
            command.AddParameter(name, value);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    public void MarkCommentSynced(long commentId)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_task_comments` SET `jira_synced` = TRUE WHERE `id` = @id");
        command.AddParameter("@id", commentId);
        command.ExecuteNonQuery();
    }

    public bool SetJiraKey(long taskId, string jiraKey)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_tasks` SET `jira_key` = @jira, `updated` = `updated` WHERE `id` = @id AND `jira_key` IS NULL");
        command.AddParameter("@jira", jiraKey);
        command.AddParameter("@id", taskId);
        return command.ExecuteNonQuery() == 1;
    }

    public bool SetJiraKeyPendingLabelSync(long taskId, string jiraKey, string? jiraSyncedHash)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_tasks` SET `jira_key` = @jira, `jira_synced_hash` = @hash, " +
            "`jira_labels_synced` = FALSE, `updated` = `updated` WHERE `id` = @id AND `jira_key` IS NULL");
        command.AddParameter("@jira", jiraKey);
        command.AddParameter("@hash", (object?)jiraSyncedHash ?? DBNull.Value);
        command.AddParameter("@id", taskId);
        return command.ExecuteNonQuery() == 1;
    }

    public void ReconcileJiraFlagsAndSync(
        WorkTask expectedTask, IReadOnlyCollection<string> labels, string? jiraSyncedHash)
    {
        var flags = labels.Select(label => label.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (flags.Any(flag => !TaskKeys.IsValidFlagKey(flag)))
        {
            throw new InvalidOperationException("Jira labels must be valid task flag keys before they can be imported.");
        }

        if (expectedTask.JiraKey is null)
        {
            throw new InvalidOperationException("Only a Jira-backed task can reconcile Jira labels.");
        }

        using var connection = connectionFactory.CreateConnection();
        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        try
        {
            List<string> currentFlags;
            bool snapshotIsCurrent;
            using (var read = CreateTransactionCommand(
                """
                SELECT t.`title`, t.`description`, t.`flow_step`, t.`jira_key`, t.`jira_synced_hash`,
                    t.`updated`, t.`jira_labels_synced`, f.`flag_key`
                FROM `agent_tasks` t LEFT JOIN `agent_task_flags` f ON f.`task_id` = t.`id`
                WHERE t.`id` = @id
                ORDER BY f.`flag_key`
                FOR UPDATE
                """,
                connection, transaction, ("@id", (object)expectedTask.Id)))
            {
                using var reader = read.ExecuteReader();
                currentFlags = [];
                var found = false;
                var unchanged = false;
                while (reader.Read())
                {
                    if (!found)
                    {
                        found = true;
                        unchanged = reader.GetString(0) == expectedTask.Title &&
                            reader.GetString(1) == expectedTask.Description &&
                            reader.GetString(2) == expectedTask.StepKey &&
                            NullableString(reader, 3) == expectedTask.JiraKey &&
                            NullableString(reader, 4) == expectedTask.JiraSyncedHash &&
                            reader.GetDateTime(5) == expectedTask.Updated &&
                            !Convert.ToBoolean(reader.GetValue(6));
                    }

                    if (!reader.IsDBNull(7))
                    {
                        currentFlags.Add(reader.GetString(7));
                    }
                }

                snapshotIsCurrent = found && unchanged &&
                    currentFlags.SequenceEqual(expectedTask.Flags.OrderBy(flag => flag, StringComparer.Ordinal));
            }

            if (!snapshotIsCurrent)
            {
                transaction.Rollback();
                return;
            }

            if (flags.Length > 0)
            {
                var registerParameters = flags.Select((flag, index) => ($"@flag{index}", (object)flag)).ToArray();
                using (var register = CreateTransactionCommand(
                    "INSERT IGNORE INTO `task_flags` (`flag_key`, `name`, `description`) VALUES " +
                    string.Join(", ", flags.Select((_, index) => $"(@flag{index}, @flag{index}, '')")),
                    connection, transaction, registerParameters))
                {
                    register.ExecuteNonQuery();
                }

                var addParameters = new List<(string Name, object Value)> { ("@task", expectedTask.Id) };
                addParameters.AddRange(registerParameters);
                using (var add = CreateTransactionCommand(
                    "INSERT INTO `agent_task_flags` (`task_id`, `flag_key`) VALUES " +
                    string.Join(", ", flags.Select((_, index) => $"(@task, @flag{index})")) +
                    " ON DUPLICATE KEY UPDATE `blocker_managed` = FALSE",
                    connection, transaction, addParameters.ToArray()))
                {
                    add.ExecuteNonQuery();
                }
            }

            var approvalLabel = ReadApprovalLabel(connection, transaction);
            var isDone = ReadIsDoneLocked(connection, transaction, expectedTask.Id);
            var wasWaiting = TaskWaiting.IsWaiting(currentFlags, approvalLabel, isDone);
            var wasWaitingBeforeSparringChange = WasWaitingBeforeSparringChange(currentFlags, approvalLabel);
            var isWaitingAfter = TaskWaiting.IsWaiting(currentFlags.Concat(flags), approvalLabel, isDone);

            using (var update = CreateTransactionCommand(
                """
                UPDATE `agent_tasks`
                SET `jira_synced_hash` = @hash, `jira_labels_synced` = TRUE, `updated` = `updated`,
                    `waiting_since` = CASE WHEN @waiting = FALSE THEN NULL
                        WHEN @wasWaiting = TRUE AND @wasWaitingBeforeSparringChange = TRUE THEN `waiting_since`
                        ELSE COALESCE(`waiting_since`, @now) END
                WHERE `id` = @id AND `jira_labels_synced` = FALSE
                """,
                connection, transaction,
                ("@hash", (object?)jiraSyncedHash ?? DBNull.Value),
                ("@id", expectedTask.Id),
                ("@now", DateTime.UtcNow),
                ("@waiting", isWaitingAfter),
                ("@wasWaiting", wasWaiting),
                ("@wasWaitingBeforeSparringChange", wasWaitingBeforeSparringChange)))
            {
                update.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            try
            {
                transaction.Rollback();
            }
            catch
            {
                // Preserve the reconciliation error if the connection itself has failed.
            }

            throw;
        }
    }

    private static IDbCommand CreateTransactionCommand(
        string sql, IDbConnection connection, IDbTransaction? transaction,
        params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    public void SetJiraSyncedHash(long taskId, string hash)
    {
        // Keeps `updated`: syncing to Jira is not a change of the task.
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_tasks` SET `jira_synced_hash` = @hash, `updated` = `updated` " +
            "WHERE `id` = @id AND `jira_labels_synced` = TRUE");
        command.AddParameter("@hash", hash);
        command.AddParameter("@id", taskId);
        command.ExecuteNonQuery();
    }

    public void SaveStep(TaskFlowStep step)
    {
        using var command = connectionFactory.CreateCommand(
            """
            INSERT INTO `task_flow_steps` (`step_key`, `name`, `description`, `sort_order`, `category`, `is_initial`,
                `jira_status`, `auto_advance_to`, `auto_advance_when`)
            VALUES (@key, @name, @description, @sort, @category, @initial, @jira, @to, @when)
            ON DUPLICATE KEY UPDATE `name` = VALUES(`name`), `description` = VALUES(`description`),
                `sort_order` = VALUES(`sort_order`), `category` = VALUES(`category`), `is_initial` = VALUES(`is_initial`),
                `jira_status` = VALUES(`jira_status`), `auto_advance_to` = VALUES(`auto_advance_to`),
                `auto_advance_when` = VALUES(`auto_advance_when`)
            """);
        command.AddParameter("@key", step.Key);
        command.AddParameter("@name", step.Name);
        command.AddParameter("@description", step.Description);
        command.AddParameter("@sort", step.SortOrder);
        command.AddParameter("@category", step.Category.ToString());
        command.AddParameter("@initial", step.IsInitial);
        command.AddParameter("@jira", (object?)step.JiraStatus ?? DBNull.Value);
        command.AddParameter("@to", (object?)step.AutoAdvanceTo ?? DBNull.Value);
        command.AddParameter("@when", (object?)step.AutoAdvanceWhen?.ToString() ?? DBNull.Value);
        command.ExecuteNonQuery();
        if (step.IsInitial)
        {
            using var others = connectionFactory.CreateCommand(
                "UPDATE `task_flow_steps` SET `is_initial` = FALSE WHERE `step_key` <> @key");
            others.AddParameter("@key", step.Key);
            others.ExecuteNonQuery();
        }
    }

    public bool DeleteStep(string key)
    {
        using var command = connectionFactory.CreateCommand(
            """
            DELETE FROM `task_flow_steps` WHERE `step_key` = @key AND `is_system` = FALSE
                AND NOT EXISTS (SELECT 1 FROM `agent_tasks` WHERE `flow_step` = @key)
            """);
        command.AddParameter("@key", key);
        return command.ExecuteNonQuery() > 0;
    }

    public void SaveFlag(TaskFlag flag)
    {
        using var command = connectionFactory.CreateCommand(
            """
            INSERT INTO `task_flags` (`flag_key`, `name`, `description`) VALUES (@key, @name, @description)
            ON DUPLICATE KEY UPDATE `name` = VALUES(`name`), `description` = VALUES(`description`)
            """);
        command.AddParameter("@key", flag.Key);
        command.AddParameter("@name", flag.Name);
        command.AddParameter("@description", flag.Description);
        command.ExecuteNonQuery();
    }

    public bool DeleteFlag(string key)
    {
        using var command = connectionFactory.CreateCommand(
            """
            DELETE FROM `task_flags` WHERE `flag_key` = @key AND `is_system` = FALSE
                AND NOT EXISTS (SELECT 1 FROM `agent_task_flags` WHERE `flag_key` = @key)
            """);
        command.AddParameter("@key", key);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Returns the key of the step named by key or display name (case-insensitive).</summary>
    private string ResolveStep(string step)
    {
        var trimmed = step.Trim();
        var steps = GetSteps();
        return (steps.FirstOrDefault(candidate => string.Equals(candidate.Key, trimmed, StringComparison.Ordinal))
                ?? steps.FirstOrDefault(candidate => string.Equals(candidate.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                ?? steps.FirstOrDefault(candidate => string.Equals(candidate.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            ?.Key ?? throw new InvalidOperationException($"Flow step '{step}' does not exist in task_flow_steps.");
    }

    private List<string> ReadFlags(string key)
    {
        using var command = connectionFactory.CreateCommand(
            """
            SELECT f.`flag_key` FROM `agent_task_flags` f JOIN `agent_tasks` t ON t.`id` = f.`task_id`
            WHERE t.`task_key` = @key
            """);
        command.AddParameter("@key", key.Trim());
        using var reader = command.ExecuteReader();
        var flags = new List<string>();
        while (reader.Read()) flags.Add(reader.GetString(0));
        return flags;
    }

    private static int sparringBackfillDone;

    /// <summary>
    /// Once per process (idempotent): stamps waiting_since on sparring tasks that the current rule classifies as waiting
    /// but the previous rule did not (sparring, not ready, not tech-discussion/approved, no approval/closer-look flag).
    /// Rows that were already waiting under the old rule keep their NULL (unknown start).
    /// </summary>
    private void BackfillSparringWaitingSince()
    {
        if (Volatile.Read(ref sparringBackfillDone) == 1) return;
        try
        {
            // Done tasks never wait: clear stale waiting_since left on them.
            using (var cleanup = connectionFactory.CreateCommand(
                """
                UPDATE `agent_tasks` t SET t.`waiting_since` = NULL, t.`updated` = t.`updated`
                WHERE t.`waiting_since` IS NOT NULL
                  AND EXISTS (SELECT 1 FROM `task_flow_steps` s WHERE s.`step_key` = t.`flow_step` AND s.`category` = 'Done')
                """))
            {
                cleanup.ExecuteNonQuery();
            }

            using var command = connectionFactory.CreateCommand(
                $"""
                UPDATE `agent_tasks` t SET t.`waiting_since` = @now, t.`updated` = t.`updated`
                WHERE t.`waiting_since` IS NULL
                  AND NOT EXISTS (SELECT 1 FROM `task_flow_steps` s WHERE s.`step_key` = t.`flow_step` AND s.`category` = 'Done')
                  AND EXISTS (SELECT 1 FROM `agent_task_flags` f WHERE f.`task_id` = t.`id` AND f.`flag_key` = @sparring)
                  AND NOT EXISTS (SELECT 1 FROM `agent_task_flags` f WHERE f.`task_id` = t.`id` AND f.`flag_key` IN
                      (@tech, @approved, @ready, @closer,
                       COALESCE((SELECT `label_name` FROM `workflow_labels`
                                 WHERE `code_key` = 'ApprovalLabel' AND `agent_name` = 'aiagent' LIMIT 1), @approval)))
                """);
            command.AddParameter("@now", DateTime.UtcNow);
            command.AddParameter("@sparring", SparringFlags.Sparring);
            command.AddParameter("@tech", SparringFlags.TechDiscussion);
            command.AddParameter("@approved", SparringFlags.Approved);
            command.AddParameter("@ready", SparringFlags.Ready);
            command.AddParameter("@closer", TaskWaiting.NeedsCloserLookFlag);
            command.AddParameter("@approval", TaskWaiting.ApprovalFlag);
            command.ExecuteNonQuery();
            Volatile.Write(ref sparringBackfillDone, 1);
        }
        catch (Exception)
        {
            // Best effort: retried on the next search.
        }
    }

    /// <summary>Applies <see cref="TaskWaiting.Next"/>: stamps @now where waiting_since is NULL, or clears it.</summary>
    private static string WaitingSinceSql(bool isWaiting, string where) => isWaiting
        ? $"UPDATE `agent_tasks` SET `waiting_since` = @now, `updated` = `updated` WHERE {where} AND `waiting_since` IS NULL"
        : $"UPDATE `agent_tasks` SET `waiting_since` = NULL, `updated` = `updated` WHERE {where} AND `waiting_since` IS NOT NULL";

    private void Touch(string key)
    {
        using var command = connectionFactory.CreateCommand(
            "UPDATE `agent_tasks` SET `updated` = CURRENT_TIMESTAMP WHERE `task_key` = @key");
        command.AddParameter("@key", key.Trim());
        command.ExecuteNonQuery();
    }

    private void RequireTask(string key)
    {
        if (Find(key) is null)
        {
            throw new KeyNotFoundException($"Task {key} does not exist.");
        }
    }

    private static List<WorkTask> ReadTasks(IBluDbCommand command)
    {
        using var reader = command.ExecuteReader();
        var tasks = new List<WorkTask>();
        while (reader.Read())
        {
            tasks.Add(new WorkTask(
                reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? TaskFlowSteps.Selected : reader.GetString(5), reader.GetString(6),
                NullableString(reader, 7), Convert.ToInt32(reader.GetValue(8)), NullableString(reader, 9),
                NullableString(reader, 10), NullableString(reader, 11), reader.GetDateTime(12), reader.GetDateTime(13))
            {
                JiraLabelsSynced = Convert.ToBoolean(reader.GetValue(14)),
                CompletedAt = reader.IsDBNull(15) ? null : reader.GetDateTime(15),
                WaitingSince = reader.IsDBNull(16) ? null : reader.GetDateTime(16),
                StepEnteredAt = reader.IsDBNull(17) ? null : reader.GetDateTime(17)
            });
        }

        return tasks;
    }

    private static List<TaskComment> ReadComments(IBluDbCommand command)
    {
        using var reader = command.ExecuteReader();
        var comments = new List<TaskComment>();
        while (reader.Read())
        {
            comments.Add(new TaskComment(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetDateTime(4),
                Convert.ToBoolean(reader.GetValue(5)))
            {
                AuthorType = Enum.TryParse<TaskCommentAuthor>(reader.GetString(6), out var type) ? type : TaskCommentAuthor.Agent,
                ReplyToId = reader.IsDBNull(7) ? null : reader.GetInt64(7)
            });
        }

        return comments;
    }

    /// <summary>Loads flags and blockers of the tasks in two queries.</summary>
    private IReadOnlyList<WorkTask> Enrich(List<WorkTask> tasks)
    {
        if (tasks.Count == 0)
        {
            return tasks;
        }

        var parameters = new List<(string Name, object Value)>();
        var ids = AddList(parameters, "id", tasks.Select(task => (object)task.Id));
        var flags = new Dictionary<long, List<string>>();
        var blockerFlags = new Dictionary<long, List<string>>();
        using (var command = connectionFactory.CreateCommand(
            $"SELECT `task_id`, `flag_key`, `blocker_managed` FROM `agent_task_flags` WHERE `task_id` IN ({ids}) ORDER BY `flag_key`"))
        {
            foreach (var (name, value) in parameters)
            {
                command.AddParameter(name, value);
            }

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var taskId = reader.GetInt64(0);
                if (!flags.TryGetValue(taskId, out var list))
                {
                    flags[taskId] = list = [];
                }

                list.Add(reader.GetString(1));
                if (Convert.ToBoolean(reader.GetValue(2)))
                {
                    if (!blockerFlags.TryGetValue(taskId, out var managed))
                    {
                        blockerFlags[taskId] = managed = [];
                    }

                    managed.Add(reader.GetString(1));
                }
            }
        }

        var blockers = new Dictionary<long, List<TaskBlocker>>();
        using (var command = connectionFactory.CreateCommand(
            $"""
            SELECT l.`blocked_task_id`, b.`task_key`, COALESCE(b.`flow_step`, 'Selected'), s.`category`, l.`origin`
            FROM `agent_task_links` l JOIN `agent_tasks` b ON b.`id` = l.`blocker_task_id`
            LEFT JOIN `task_flow_steps` s ON s.`step_key` = b.`flow_step`
            WHERE l.`blocked_task_id` IN ({ids}) ORDER BY b.`task_key`
            """))
        {
            foreach (var (name, value) in parameters)
            {
                command.AddParameter(name, value);
            }

            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var taskId = reader.GetInt64(0);
                if (!blockers.TryGetValue(taskId, out var list))
                {
                    blockers[taskId] = list = [];
                }

                list.Add(new TaskBlocker(
                    reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : Enum.Parse<TaskStepCategory>(reader.GetString(3)),
                    reader.IsDBNull(4) ? TaskLinkOrigins.Manual : reader.GetString(4)));
            }
        }

        return tasks.Select(task => task with
        {
            Flags = flags.TryGetValue(task.Id, out var taskFlags) ? taskFlags : [],
            BlockerManagedFlags = blockerFlags.TryGetValue(task.Id, out var managedFlags) ? managedFlags : [],
            Blockers = blockers.TryGetValue(task.Id, out var taskBlockers) ? taskBlockers : []
        }).ToList();
    }

    private static string AddList<T>(List<(string Name, object Value)> parameters, string prefix, IEnumerable<T> values)
    {
        var names = new List<string>();
        foreach (var value in values)
        {
            var name = $"@{prefix}{names.Count}";
            names.Add(name);
            parameters.Add((name, value!));
        }

        return names.Count == 0 ? "NULL" : string.Join(", ", names);
    }

    private static string? NullableString(IDataRecord reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
