using System.Text.Json;
using AiAgent.Core;
using AiAgent.Providers;
using AiTeam.Tasks;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Planning;

/// <summary>
/// Triage (six decisions), split and create_tasks handling, plan storage with the
/// requirements fingerprint, labels and Jira comments. Plans are stored in agent_plans through
/// <see cref="AgentPlanStore"/>.
/// </summary>
internal sealed class AgentPlanner(
    PlanningConfiguration configuration,
    AgentPlanStore plans,
    IPlanningTasks jira,
    Func<JiraIssue, CancellationToken, Task<string>> generatePlan,
    Func<PlanningConfiguration, string, string, string, CancellationToken, Task<string>>? createParentPullRequest = null)
{
    /// <summary>
    /// Plans one issue. <paramref name="run"/> (optional) is the agent run of this unit of work: the capability
    /// begins it when the LLM is called, and this method records the failures that are not exceptions.
    /// </summary>
    public async Task PlanAsync(
        long projectId, JiraIssue candidate, CancellationToken cancellationToken,
        AiAgent.Metrics.IAgentRun? run = null)
    {
        var issue = await jira.GetIssueAsync(candidate.Key, cancellationToken);
        if (string.Equals(issue.StatusName, candidate.StatusName, StringComparison.Ordinal))
        {
            if (issue.Labels.Contains(configuration.WorkerPickupLabel))
            {
                await ReportIgnoredAsync(issue.Key, $"it already has the \"{configuration.WorkerPickupLabel}\" label, so the builder owns it.", cancellationToken);
            }
            else if (issue.Labels.Contains(configuration.FailureLabel))
            {
                await ReportIgnoredAsync(issue.Key, $"it has the \"{configuration.FailureLabel}\" label. Remove the label to retry.", cancellationToken);
            }
        }
        if (issue.Labels.Contains(configuration.WorkerPickupLabel) ||
            issue.Labels.Contains(configuration.FailureLabel) ||
            !string.Equals(issue.StatusName, candidate.StatusName, StringComparison.Ordinal))
        {
            return;
        }
        var requirementsHash = ManagerPlan.Fingerprint(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl);
        var storedPlan = plans.Find(issue.Key);
        if (storedPlan is not null && storedPlan.ManagerProjectId != projectId)
        {
            plans.RebindProject(projectId, issue.Key);
            storedPlan = storedPlan with { ManagerProjectId = projectId };
        }

        var reusable = storedPlan is not null &&
            storedPlan.IsCurrent(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl);
        if (!reusable && storedPlan is not null &&
            TriageResult.ReadMarker(storedPlan.Plan) == TriageDecision.CreateTasks &&
            HasCreateTaskProgress(storedPlan.Plan))
        {
            throw new InvalidOperationException(
                $"The create_tasks plan for {issue.Key} no longer matches the source issue. " +
                "Reconcile its existing Jira tasks before replanning.");
        }
        var hasApprovalLabel = issue.Labels.Contains(configuration.ApprovalLabel);
        var hasApprovedLabel = issue.Labels.Contains(configuration.ApprovedLabel);
        var newlyHeld = false;
        var approvalRequired = false;
        string? gatedReason = null;
        if (storedPlan is not null && IsDependencyHold(storedPlan.Plan))
        {
            var hold = ReadDependencyHold(storedPlan.Plan);
            var blocking = new List<string>();
            foreach (var dependency in hold.Dependencies)
            {
                var dependencyIssue = await jira.GetIssueAsync(dependency, cancellationToken);
                if (!string.Equals(dependencyIssue.StatusName, configuration.DoneStatus, StringComparison.OrdinalIgnoreCase))
                {
                    blocking.Add($"{dependency} ({dependencyIssue.StatusName})");
                }
            }
            foreach (var blocker in JiraWorkflowRules.OpenBlockers(issue.Blockers, configuration.DoneStatus))
            {
                if (!hold.Dependencies.Contains(blocker.Key, StringComparer.OrdinalIgnoreCase))
                {
                    blocking.Add($"{blocker.Key} ({blocker.StatusName})");
                }
            }
            if (blocking.Count > 0)
            {
                await ReportIgnoredAsync(
                    issue.Key,
                    $"it is waiting for its dependencies to be done ({configuration.DoneStatus}): {string.Join(", ", blocking)}.",
                    cancellationToken);
                return;
            }
            if (!string.Equals(issue.StatusName, configuration.SelectedStatus, StringComparison.OrdinalIgnoreCase))
            {
                await jira.TransitionToAsync(issue.Key, configuration.SelectedStatus, cancellationToken);
                issue = await jira.GetIssueAsync(issue.Key, cancellationToken);
            }
            plans.ReplacePlan(issue.Key, storedPlan.RequirementsHash!, hold.Plan);
            storedPlan = plans.Find(issue.Key);
            reusable = storedPlan is not null &&
                storedPlan.IsCurrent(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl);
        }
        if (reusable && IsSplitProposal(storedPlan!.Plan))
        {
            await HandleSplitProposalAsync(projectId, issue, storedPlan, hasApprovedLabel, cancellationToken);
            return;
        }
        if (reusable && TriageResult.ReadMarker(storedPlan!.Plan) is { } storedDecision)
        {
            if (storedDecision == TriageDecision.CreateTasks)
            {
                // Resumes an interrupted run: only tasks without a stored key are created.
                await ClearIgnoredLabelAsync(issue, cancellationToken);
                await CompleteCreateTasksAsync(issue.Key, cancellationToken);
                return;
            }
            if (storedDecision is TriageDecision.AnalysisOnly or TriageDecision.Split)
            {
                await ClearIgnoredLabelAsync(issue, cancellationToken);
            }
            if (!storedPlan.PostedToJira && storedDecision == TriageDecision.Split)
            {
                await CompleteSplitAsync(
                    issue.Key, storedPlan.Plan, storedPlan.RequirementsHash!, cancellationToken);
                return;
            }
            else if (storedPlan.PostedToJira && storedDecision == TriageDecision.AnalysisOnly)
            {
                if (!string.Equals(issue.StatusName, configuration.AnalysisOnlyStatus, StringComparison.OrdinalIgnoreCase))
                {
                    await jira.TransitionToAsync(issue.Key, configuration.AnalysisOnlyStatus, cancellationToken);
                }
                return;
            }
            else if (storedPlan.PostedToJira && storedDecision == TriageDecision.Split)
            {
                await ReleaseSubtasksAsync(
                    issue.Key, storedPlan.Plan, storedPlan.RequirementsHash!, cancellationToken);
                return;
            }
            else if (storedDecision == TriageDecision.NeedsApproval)
            {
                plans.MarkHumanGated(issue.Key, "approval");
                approvalRequired = true;
                if (storedPlan.PostedToJira && !hasApprovedLabel)
                {
                    await ReportIgnoredAsync(issue.Key, $"it is waiting for approval (add the \"{configuration.ApprovedLabel}\" label).", cancellationToken);
                    return;
                }
            }
            else if (storedPlan.PostedToJira && issue.Labels.Contains(configuration.ClarificationLabel))
            {
                await ReportIgnoredAsync(issue.Key, $"it is waiting for clarification (remove the \"{configuration.ClarificationLabel}\" label once answered).", cancellationToken);
                return;
            }
            else if (!storedPlan.PostedToJira && storedDecision != TriageDecision.NeedsApproval)
            {
                reusable = false;
            }
            else
            {
                reusable = false;
            }
        }

        await ClearIgnoredLabelAsync(issue, cancellationToken);

        if (!reusable)
        {
            await jira.RemoveLabelAsync(issue.Key, configuration.AnalyzedLabel, cancellationToken);
            if (configuration.PickupLabel != configuration.AnalyzedLabel)
            {
                await jira.RemoveLabelAsync(issue.Key, configuration.PickupLabel, cancellationToken);
            }
            foreach (var staleLabel in new[] { configuration.ClarificationLabel, configuration.ApprovalLabel, configuration.ApprovedLabel }
                .Where(label => issue.Labels.Contains(label)))
            {
                await jira.RemoveLabelAsync(issue.Key, staleLabel, cancellationToken);
            }
            hasApprovalLabel = false;
            hasApprovedLabel = false;
            // The conversation carries the answers to earlier clarification questions and other remarks of people.
            issue = issue with { Conversation = await jira.GetConversationAsync(issue.Key, cancellationToken) };
            var plan = await generatePlan(issue, cancellationToken);
            if (string.IsNullOrWhiteSpace(plan))
            {
                throw new InvalidDataException("The agent returned an empty implementation plan.");
            }
            var latest = await jira.GetIssueAsync(issue.Key, cancellationToken);
            var discardReason = DiscardReason(issue, latest, requirementsHash);
            if (discardReason is not null)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, "Planner",
                    $"Discarding plan for {issue.Key}: the issue changed or was claimed during planning ({discardReason}).");
                run?.Fail($"The plan was discarded: the issue changed or was claimed during planning ({discardReason}).");
                return;
            }

            if (!(TriageResult.TryParse(plan, out var triage) && triage is not null))
            {
                run?.Fail("The agent returned a plan that is not valid triage JSON.");
            }

            if (triage is not null)
            {
                var decision = triage.Decision == TriageDecision.Small && !configuration.AutoApproveSmallChanges
                    ? TriageDecision.NeedsApproval
                    : triage.Decision;
                switch (decision)
                {
                    case TriageDecision.Clarify:
                        await ApplyClarifyAsync(projectId, issue, triage, requirementsHash, cancellationToken);
                        return;
                    case TriageDecision.AnalysisOnly:
                        await ApplyAnalysisOnlyAsync(projectId, issue, triage, requirementsHash, cancellationToken);
                        return;
                    case TriageDecision.Split:
                        await ProposeSplitAsync(projectId, issue, triage, requirementsHash, cancellationToken);
                        return;
                    case TriageDecision.CreateTasks:
                        await ApplyCreateTasksAsync(projectId, issue, triage, requirementsHash, cancellationToken);
                        return;
                    case TriageDecision.NeedsApproval:
                        plan = triage.RiskAreas.Count == 0
                            ? triage.Plan
                            : $"{triage.Plan}\n\nRisk areas requiring human approval: {string.Join(", ", triage.RiskAreas)}";
                        plan = ManagerPlanMarker(TriageDecision.NeedsApproval, plan);
                        await jira.AddLabelAsync(issue.Key, configuration.ApprovalLabel, cancellationToken);
                        hasApprovalLabel = true;
                        newlyHeld = true;
                        approvalRequired = true;
                        gatedReason = "approval";
                        break;
                    default:
                        plan = triage.Plan;
                        break;
                }
            }
            else if (!configuration.AutoApproveSmallChanges)
            {
                // Plain-text plans carry no triage decision, so hold them for approval when auto-approval is off.
                plan = ManagerPlanMarker(TriageDecision.NeedsApproval, plan);
                await jira.AddLabelAsync(issue.Key, configuration.ApprovalLabel, cancellationToken);
                hasApprovalLabel = true;
                newlyHeld = true;
                approvalRequired = true;
                gatedReason = "approval";
            }

            if (!configuration.AutoApproveSmallChanges && !approvalRequired)
            {
                plan = ManagerPlanMarker(TriageDecision.NeedsApproval, plan);
                await jira.AddLabelAsync(issue.Key, configuration.ApprovalLabel, cancellationToken);
                hasApprovalLabel = true;
                newlyHeld = true;
                approvalRequired = true;
                gatedReason = "approval";
            }
            plans.Save(projectId, issue.Key, plan, requirementsHash, issue.UpdatedAt);
            if (gatedReason is not null)
            {
                plans.MarkHumanGated(issue.Key, gatedReason);
            }
            storedPlan = new ManagerPlan(plan, false, requirementsHash, issue.UpdatedAt);
        }
        else if (storedPlan!.PostedToJira &&
            !(hasApprovedLabel && (hasApprovalLabel || approvalRequired)) &&
            issue.Labels.Contains(configuration.AnalyzedLabel) &&
            issue.Labels.Contains(configuration.PickupLabel))
        {
            return;
        }

        if (!storedPlan!.PostedToJira)
        {
            foreach (var comment in PlanningPrompts.BuildPlanComments(TriageResult.StripMarker(storedPlan.Plan)))
            {
                await jira.AddCommentAsync(issue.Key, comment, cancellationToken);
            }
            if (newlyHeld)
            {
                await jira.AddCommentAsync(
                    issue.Key,
                    "This change touches authentication, database or architecture, so a human must approve the plan first. " +
                    $"Add the `{configuration.ApprovedLabel}` label to release it to the builder. " +
                    "Editing the title or description discards this plan and triggers a new triage.",
                    cancellationToken);
            }
            plans.MarkPostedToJira(issue.Key, requirementsHash);
        }

        if ((approvalRequired || hasApprovalLabel) && !hasApprovedLabel)
        {
            AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Plan for {issue.Key} is awaiting human approval.");
            return;
        }

        var beforeHandoff = await jira.GetIssueAsync(issue.Key, cancellationToken);
        if (beforeHandoff.Labels.Contains(configuration.WorkerPickupLabel) ||
            beforeHandoff.Labels.Contains(configuration.FailureLabel) ||
            !string.Equals(beforeHandoff.StatusName, issue.StatusName, StringComparison.Ordinal) ||
            !storedPlan.IsCurrent(beforeHandoff.Summary, beforeHandoff.Description, configuration.GitHubRepositoryUrl))
        {
            AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Deferring handoff for {issue.Key}: the issue changed or was claimed.");
            return;
        }
        // Blocked tasks are still analyzed (and approved), but never handed to the builder while a blocker is open.
        var openBlockers = JiraWorkflowRules.OpenBlockers(beforeHandoff.Blockers, configuration.DoneStatus);
        if (openBlockers.Count > 0)
        {
            await ReportIgnoredAsync(
                issue.Key,
                $"it is blocked by tasks that are not {configuration.DoneStatus} yet: {JiraWorkflowRules.DescribeBlockers(openBlockers)}. " +
                "The plan is ready; the task is handed to the builder when all blockers are done.",
                cancellationToken);
            return;
        }
        if (configuration.PickupLabel != configuration.AnalyzedLabel)
        {
            await jira.AddLabelAsync(issue.Key, configuration.PickupLabel, cancellationToken);
        }
        await jira.AddLabelAsync(issue.Key, configuration.AnalyzedLabel, cancellationToken);
        if (approvalRequired)
        {
            plans.ReplacePlan(issue.Key, requirementsHash, TriageResult.StripMarker(storedPlan.Plan));
        }
        if (approvalRequired || hasApprovalLabel)
        {
            await jira.RemoveLabelAsync(issue.Key, configuration.ApprovalLabel, cancellationToken);
            await jira.RemoveLabelAsync(issue.Key, configuration.ApprovedLabel, cancellationToken);
        }
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Plan for {issue.Key} stored in Jira and agent_plans.");
    }

    /// <summary>
    /// A sparring task whose plan a person approved: generates fully specified sub-tasks from the discussion and creates
    /// them like an approved split (their plans are the approved descriptions, so they skip triage and never ask
    /// questions). Later cycles only release the sub-tasks as their dependencies finish.
    /// </summary>
    public async Task ApplySparringAsync(
        long projectId, JiraIssue candidate, Func<JiraIssue, CancellationToken, Task<string>> generateSubtasks,
        CancellationToken cancellationToken, AiAgent.Metrics.IAgentRun? run = null)
    {
        var issue = await jira.GetIssueAsync(candidate.Key, cancellationToken);
        if (!issue.Labels.Contains(SparringFlags.Sparring) || !issue.Labels.Contains(SparringFlags.Approved) ||
            issue.Labels.Contains(configuration.WorkerPickupLabel) || issue.Labels.Contains(configuration.FailureLabel))
        {
            return;
        }

        var requirementsHash = ManagerPlan.Fingerprint(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl);
        var storedPlan = plans.Find(issue.Key);
        if (storedPlan is not null &&
            storedPlan.IsCurrent(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl) &&
            TriageResult.ReadMarker(storedPlan.Plan) == TriageDecision.Split)
        {
            if (storedPlan.PostedToJira)
            {
                await ReleaseSubtasksAsync(issue.Key, storedPlan.Plan, requirementsHash, cancellationToken);
            }
            else
            {
                await CompleteSplitAsync(issue.Key, storedPlan.Plan, requirementsHash, cancellationToken);
            }

            return;
        }

        if (storedPlan is not null && TriageResult.ReadMarker(storedPlan.Plan) == TriageDecision.Split)
        {
            // The sub-tasks exist but the title or description changed since: never create a second set.
            throw new InvalidOperationException(
                $"The title or description of {issue.Key} changed after its sparring sub-tasks were created. " +
                "Reconcile the existing sub-tasks before retrying.");
        }

        // The sub-tasks to create are checkpointed on the main task before the first one is created, with a correlation id
        // each; every created key is recorded right away. A rerun resumes from the checkpoint and never asks the model again.
        SparringState? state = null;
        if (storedPlan is not null && IsSparringCheckpoint(storedPlan.Plan))
        {
            var checkpoint = ReadSparringCheckpoint(storedPlan.Plan);
            if (storedPlan.IsCurrent(issue.Summary, issue.Description, configuration.GitHubRepositoryUrl))
            {
                state = checkpoint;
            }
            else if (checkpoint.Subtasks.Any(subtask => subtask.Key is not null))
            {
                throw new InvalidOperationException(
                    $"The title or description of {issue.Key} changed after some of its sparring sub-tasks were created " +
                    $"({string.Join(", ", checkpoint.Subtasks.Where(subtask => subtask.Key is not null).Select(subtask => subtask.Key))}). " +
                    "Reconcile the existing sub-tasks before retrying.");
            }
        }

        if (state is null)
        {
            issue = issue with { Conversation = await jira.GetConversationAsync(issue.Key, cancellationToken) };
            var output = await generateSubtasks(issue, cancellationToken);
            if (!TriageResult.TryParse(output, out var triage) || triage is null || triage.Decision != TriageDecision.Split)
            {
                run?.Fail("The agent did not return valid sub-tasks for the approved sparring plan.");
                throw new InvalidDataException("The agent did not return valid sub-tasks for the approved sparring plan.");
            }

            var latest = await jira.GetIssueAsync(issue.Key, cancellationToken);
            var reason = latest.Labels.Contains(SparringFlags.Approved)
                ? DiscardReason(issue, latest, requirementsHash)
                : "the approval was withdrawn";
            if (reason is not null)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, "Planner",
                    $"Discarding sparring sub-tasks for {issue.Key}: the task changed during planning ({reason}).");
                return;
            }

            // Execution order, so the dependencies of a sub-task are created (and have keys) before it.
            state = new SparringState(triage.Plan, triage.ExecutionOrder()
                .Select(index => triage.Subtasks[index])
                .Select(subtask => new SparringSubtask(
                    subtask.Title, subtask.Description, subtask.DependsOn.ToArray(), Guid.NewGuid().ToString("N"), null))
                .ToArray());
            plans.Save(projectId, issue.Key, SparringCheckpoint(state), requirementsHash, issue.UpdatedAt);
        }

        // A person approved the plan in the dashboard; the parent pull request is never merged automatically.
        plans.MarkHumanGated(issue.Key, "sparring");
        await CreateSparringSubtasksAsync(projectId, issue, state, requirementsHash, cancellationToken);
    }

    private async Task CreateSparringSubtasksAsync(
        long projectId, JiraIssue issue, SparringState state, string requirementsHash, CancellationToken cancellationToken)
    {
        var projectKey = TaskKeys.ProjectOf(issue.Key);
        var subtasks = state.Subtasks.ToArray();
        var keyByTitle = subtasks
            .Where(subtask => subtask.Key is not null)
            .ToDictionary(subtask => NormalizeTitle(subtask.Title), subtask => subtask.Key!);
        for (var index = 0; index < subtasks.Length; index++)
        {
            var subtask = subtasks[index];
            var dependencies = subtask.DependsOn.Select(title => keyByTitle[NormalizeTitle(title)]).ToArray();
            var key = subtask.Key;
            if (key is null)
            {
                // Created before a failure but not recorded yet: found by its correlation id instead of created again.
                key = await jira.FindTaskByCorrelationIdAsync(projectKey, subtask.CorrelationId, cancellationToken)
                    ?? await jira.CreateSubtaskAsync(
                        issue.Key, subtask.Title, SubtaskDescription(issue.Key, subtask.Description, dependencies),
                        cancellationToken, subtask.CorrelationId);
                subtasks[index] = subtask with { Key = key };
                keyByTitle[NormalizeTitle(subtask.Title)] = key;
                plans.ReplacePlan(issue.Key, requirementsHash, SparringCheckpoint(state with { Subtasks = subtasks }));
                AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Created sparring sub-task {key} \"{subtask.Title}\" of {issue.Key}.");
            }

            await SetUpSubtaskAsync(projectId, issue, key, subtask.Description, dependencies, cancellationToken);
        }

        var split = new SplitState(state.Plan, subtasks.Select(subtask => new SplitSubtask(
            subtask.Key!, subtask.Title, subtask.DependsOn.Select(title => keyByTitle[NormalizeTitle(title)]).ToArray())).ToArray());
        SaveTriaged(projectId, issue, TriageDecision.Split, JsonSerializer.Serialize(split), requirementsHash);
        await CompleteSplitAsync(
            issue.Key, ManagerPlanMarker(TriageDecision.Split, JsonSerializer.Serialize(split)), requirementsHash, cancellationToken);
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Created {subtasks.Length} sparring sub-task(s) of {issue.Key}.");
    }

    private const string SparringCheckpointMarker = "[triage:sparring_subtasks]";

    private static string SparringCheckpoint(SparringState state) =>
        $"{SparringCheckpointMarker}\n{JsonSerializer.Serialize(state)}";

    private static bool IsSparringCheckpoint(string plan) =>
        plan.StartsWith(SparringCheckpointMarker, StringComparison.Ordinal);

    private static SparringState ReadSparringCheckpoint(string plan) =>
        JsonSerializer.Deserialize<SparringState>(plan[SparringCheckpointMarker.Length..].TrimStart('\r', '\n'))
            ?? throw new InvalidDataException("The stored sparring sub-tasks are invalid.");

    private sealed record SparringSubtask(
        string Title, string Description, string[] DependsOn, string CorrelationId, string? Key);

    private sealed record SparringState(string Plan, SparringSubtask[] Subtasks);

    public async Task ReportExcludedIssuesAsync(string jiraProjectKey, CancellationToken cancellationToken)
    {
        var issues = await jira.SearchAsync(
            TaskQuery.ForProject(jiraProjectKey) with
            {
                Steps = [configuration.SelectedStatus],
                RequireJiraLabelsSynced = true
            },
            cancellationToken);
        foreach (var issue in issues)
        {
            if (issue.Labels.Contains(configuration.WorkerPickupLabel))
            {
                await ReportIgnoredAsync(issue.Key, $"it already has the \"{configuration.WorkerPickupLabel}\" label, so the builder owns it.", cancellationToken);
            }
            else if (issue.Labels.Contains(configuration.FailureLabel))
            {
                await ReportIgnoredAsync(issue.Key, $"it has the \"{configuration.FailureLabel}\" label. Remove the label to retry.", cancellationToken);
            }
        }
    }

    private async Task ApplyClarifyAsync(
        long projectId, JiraIssue issue, TriageResult triage, string requirementsHash, CancellationToken cancellationToken)
    {
        var text = string.Join("\n", triage.Questions.Select((question, index) => $"{index + 1}. {question}"));
        SaveTriaged(projectId, issue, TriageDecision.Clarify, text, requirementsHash);
        plans.MarkHumanGated(issue.Key, "clarify");
        await jira.AddCommentAsync(
            issue.Key,
            "The requirements need clarification before aiAgent can plan this task:\n\n" + text +
            "\n\nUpdate the title or description with the answers to trigger a new triage. " +
            $"No code was implemented and the task was not handed to the builder.",
            cancellationToken);
        plans.MarkPostedToJira(issue.Key, requirementsHash);
        await jira.AddLabelAsync(issue.Key, configuration.ClarificationLabel, cancellationToken);
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Requested clarification for {issue.Key}.");
    }

    private async Task ApplyAnalysisOnlyAsync(
        long projectId, JiraIssue issue, TriageResult triage, string requirementsHash, CancellationToken cancellationToken)
    {
        SaveTriaged(projectId, issue, TriageDecision.AnalysisOnly, triage.Analysis, requirementsHash);
        foreach (var comment in PlanningPrompts.BuildComments(
            triage.Analysis, part => $"Analysis (generated by aiAgent, part {part}):"))
        {
            await jira.AddCommentAsync(issue.Key, comment, cancellationToken);
        }
        plans.MarkPostedToJira(issue.Key, requirementsHash);
        await jira.TransitionToAsync(issue.Key, configuration.AnalysisOnlyStatus, cancellationToken);
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Analysis for {issue.Key} posted; moved to {configuration.AnalysisOnlyStatus}.");
    }

    private async Task ApplyCreateTasksAsync(
        long projectId, JiraIssue issue, TriageResult triage, string requirementsHash, CancellationToken cancellationToken)
    {
        var tasks = triage.TaskExecutionOrder()
            .Select(index => triage.Tasks[index])
            .Select(task => new RequestedTask(
                task.Title, task.Description, task.DependsOn.ToArray(), null, Guid.NewGuid().ToString("N")))
            .ToArray();
        SaveTriaged(
            projectId, issue, TriageDecision.CreateTasks,
            JsonSerializer.Serialize(new CreateTasksState(triage.Plan, tasks)), requirementsHash);
        await CompleteCreateTasksAsync(issue.Key, cancellationToken);
    }

    // Creates the requested top-level tasks in dependency order. The stored state is updated after every
    // created issue, so a rerun after a failure continues with the remaining tasks instead of duplicating them.
    private async Task CompleteCreateTasksAsync(string issueKey, CancellationToken cancellationToken)
    {
        var storedPlan = plans.Find(issueKey)
            ?? throw new InvalidOperationException($"The create_tasks plan for {issueKey} is missing.");
        var requirementsHash = storedPlan.RequirementsHash!;
        var state = JsonSerializer.Deserialize<CreateTasksState>(TriageResult.StripMarker(storedPlan.Plan))
            ?? throw new InvalidDataException("The stored create_tasks state is invalid.");
        var projectKey = TaskKeys.ProjectOf(issueKey);
        var tasks = state.Tasks.ToArray();
        var keyByTitle = tasks
            .Where(task => task.Key is not null)
            .ToDictionary(task => NormalizeTitle(task.Title), task => task.Key!);
        for (var index = 0; index < tasks.Length; index++)
        {
            var task = tasks[index];
            if (task.Key is not null)
            {
                continue;
            }

            var correlationId = task.CorrelationId
                ?? throw new InvalidDataException($"The create_tasks state for {issueKey} has no task correlation id.");
            var key = await jira.FindTaskByCorrelationIdAsync(projectKey, correlationId, cancellationToken);
            if (key is null)
            {
                var dependencies = task.DependsOn.Select(title => keyByTitle[NormalizeTitle(title)]).ToArray();
                var description = task.Description +
                    $"\n\nCreated by aiAgent from {issueKey}." +
                    (dependencies.Length == 0 ? string.Empty : $"\nDepends on: {string.Join(", ", dependencies)}") +
                    $"\n\nMove this task to {configuration.SelectedStatus} to have aiAgent plan and implement it.";
                key = await jira.CreateTaskAsync(
                    projectKey, task.Title, description, correlationId, cancellationToken);
            }

            tasks[index] = task with { Key = key };
            keyByTitle[NormalizeTitle(task.Title)] = key;
            plans.ReplacePlan(
                issueKey,
                requirementsHash,
                ManagerPlanMarker(TriageDecision.CreateTasks, JsonSerializer.Serialize(state with { Tasks = tasks })));
            AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Created task {key} \"{task.Title}\" from {issueKey}.");
        }

        foreach (var task in tasks.Where(task => task.DependsOn.Length > 0))
        {
            var taskKey = task.Key
                ?? throw new InvalidDataException($"The create_tasks state for {issueKey} has an uncreated task.");
            var issue = await jira.GetIssueAsync(taskKey, cancellationToken);
            foreach (var dependency in task.DependsOn.Select(title => keyByTitle[NormalizeTitle(title)]))
            {
                if (!issue.Blockers.Any(blocker =>
                    string.Equals(blocker.Key, dependency, StringComparison.OrdinalIgnoreCase)))
                {
                    await jira.LinkIssuesAsync(dependency, taskKey, cancellationToken);
                }
            }
        }

        if (!storedPlan.PostedToJira)
        {
            var listing = string.Join("\n", tasks.Select((task, index) =>
                $"{index + 1}. {task.Key} {task.Title}" +
                (task.DependsOn.Length == 0
                    ? string.Empty
                    : $" (after {string.Join(", ", task.DependsOn.Select(title => keyByTitle[NormalizeTitle(title)]))})")));
            var intro = state.Plan.Length == 0 ? string.Empty : state.Plan + "\n\n";
            var comment = $"{intro}aiAgent created these Jira tasks as requested:\n\n{listing}\n\n" +
                $"They stay in their initial status; move a task to {configuration.SelectedStatus} to have aiAgent implement it. " +
                $"This task is moved to {configuration.DoneStatus}.";
            foreach (var part in PlanningPrompts.BuildComments(
                comment, part => $"Created Jira tasks (generated by aiAgent, part {part}):"))
            {
                await jira.AddCommentAsync(issueKey, part, cancellationToken);
            }

            plans.MarkPostedToJira(issueKey, requirementsHash);
        }

        var current = await jira.GetIssueAsync(issueKey, cancellationToken);
        if (!string.Equals(current.StatusName, configuration.DoneStatus, StringComparison.OrdinalIgnoreCase))
        {
            await jira.TransitionToAsync(issueKey, configuration.DoneStatus, cancellationToken);
        }

        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Created {tasks.Length} task(s) from {issueKey}; moved it to {configuration.DoneStatus}.");
    }

    private static string NormalizeTitle(string title) => title.Trim().ToLowerInvariant();

    private static bool HasCreateTaskProgress(string storedPlan)
    {
        var state = JsonSerializer.Deserialize<CreateTasksState>(TriageResult.StripMarker(storedPlan))
            ?? throw new InvalidDataException("The stored create_tasks state is invalid.");
        return state.Tasks.Any(task => task.Key is not null || task.CorrelationId is not null);
    }

    private async Task ApplySplitAsync(
        long projectId, JiraIssue issue, TriageResult triage, string requirementsHash, CancellationToken cancellationToken)
    {
        var order = triage.ExecutionOrder();
        var keys = new string[triage.Subtasks.Count];
        var titleToIndex = triage.Subtasks
            .Select((subtask, index) => (subtask.Title.Trim().ToLowerInvariant(), index))
            .ToDictionary(entry => entry.Item1, entry => entry.index);
        foreach (var index in order)
        {
            var subtask = triage.Subtasks[index];
            var dependencies = subtask.DependsOn.Select(title => keys[titleToIndex[title.Trim().ToLowerInvariant()]]).ToArray();
            var key = await jira.CreateSubtaskAsync(
                issue.Key, subtask.Title, SubtaskDescription(issue.Key, subtask.Description, dependencies), cancellationToken);
            keys[index] = key;
            await SetUpSubtaskAsync(projectId, issue, key, subtask.Description, dependencies, cancellationToken);
        }

        var state = new SplitState(triage.Plan, order.Select(index => new SplitSubtask(
            keys[index],
            triage.Subtasks[index].Title,
            triage.Subtasks[index].DependsOn
                .Select(title => keys[titleToIndex[title.Trim().ToLowerInvariant()]]).ToArray())).ToArray());
        SaveTriaged(projectId, issue, TriageDecision.Split, JsonSerializer.Serialize(state), requirementsHash);
        foreach (var approvalLabel in new[] { configuration.ApprovalLabel, configuration.ApprovedLabel }
            .Where(label => issue.Labels.Contains(label)))
        {
            await jira.RemoveLabelAsync(issue.Key, approvalLabel, cancellationToken);
        }
        await CompleteSplitAsync(
            issue.Key, ManagerPlanMarker(TriageDecision.Split, JsonSerializer.Serialize(state)), requirementsHash, cancellationToken);
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Split {issue.Key} into {keys.Length} sub-tasks.");
    }

    private static string SubtaskDescription(string parentKey, string description, string[] dependencies) =>
        description +
        $"\n\nParent task: {parentKey}" +
        (dependencies.Length == 0 ? string.Empty : $"\nDepends on: {string.Join(", ", dependencies)}") +
        "\n\n" + BuildBranchInstructions(parentKey);

    // Stores the approved plan of a created sub-task, posts it and links its dependencies. Every step is skipped when it
    // was already done, so a rerun after a failure completes a half set-up sub-task without duplicating anything.
    private async Task SetUpSubtaskAsync(
        long projectId, JiraIssue parent, string key, string subtaskDescription, string[] dependencies,
        CancellationToken cancellationToken)
    {
        var created = await jira.GetIssueAsync(key, cancellationToken);
        var hash = ManagerPlan.Fingerprint(created.Summary, created.Description, configuration.GitHubRepositoryUrl);
        var subtaskPlan = $"{subtaskDescription}\n\nThis is part of {parent.Key}: {parent.Summary}." +
            (dependencies.Length == 0 ? string.Empty : $" Its dependencies are {string.Join(", ", dependencies)}.") +
            "\n\n" + BuildBranchInstructions(parent.Key);
        var existing = plans.Find(key);
        if (existing is null)
        {
            plans.Save(projectId, key, dependencies.Length == 0 ? subtaskPlan : DependencyHoldPlan(subtaskPlan, dependencies),
                hash, created.UpdatedAt);
            // The sub-task plan was approved by a human as part of the split proposal.
            plans.MarkHumanGated(key, "split-parent");
        }

        if (existing is null || !existing.PostedToJira)
        {
            foreach (var comment in PlanningPrompts.BuildPlanComments(subtaskPlan))
            {
                await jira.AddCommentAsync(key, comment, cancellationToken);
            }
            plans.MarkPostedToJira(key, hash);
        }

        foreach (var dependency in dependencies.Where(dependency =>
            !created.Blockers.Any(blocker => string.Equals(blocker.Key, dependency, StringComparison.OrdinalIgnoreCase))))
        {
            try
            {
                await jira.LinkIssuesAsync(dependency, key, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                AgentLog.LogOutput(DFLogLevel.ERROR, "Planner", $"Could not link {dependency} as blocking {key}: {exception.Message}");
            }
        }
    }

    private async Task ProposeSplitAsync(
        long projectId, JiraIssue issue, TriageResult triage, string requirementsHash, CancellationToken cancellationToken)
    {
        // The detailed plan is written to the parent task and approved before any sub-task exists.
        var proposal = new SplitProposal(triage.Plan, triage.Subtasks.ToArray());
        plans.Save(
            projectId,
            issue.Key,
            $"{SplitProposalMarker}\n{JsonSerializer.Serialize(proposal)}",
            requirementsHash,
            issue.UpdatedAt);
        await HandleSplitProposalAsync(
            projectId,
            issue,
            plans.Find(issue.Key)!,
            hasApprovedLabel: false,
            cancellationToken);
    }

    private async Task HandleSplitProposalAsync(
        long projectId, JiraIssue issue, ManagerPlan storedPlan, bool hasApprovedLabel, CancellationToken cancellationToken)
    {
        // Re-assert the sticky gate on every pass so a failed update after saving the proposal cannot leave the
        // parent ungated (and its PR eligible for automatic merge) once the split is approved.
        plans.MarkHumanGated(issue.Key, "split");
        var proposal = ReadSplitProposal(storedPlan.Plan);
        if (!storedPlan.PostedToJira)
        {
            await jira.AddLabelAsync(issue.Key, configuration.ApprovalLabel, cancellationToken);
            foreach (var comment in PlanningPrompts.BuildComments(
                BuildSplitProposalText(issue.Key, proposal),
                part => $"Implementation plan for splitting this task (generated by aiAgent, part {part}):"))
            {
                await jira.AddCommentAsync(issue.Key, comment, cancellationToken);
            }
            await jira.AddCommentAsync(
                issue.Key,
                "A task that is split into sub-tasks always needs human approval of the full plan first. " +
                $"Add the `{configuration.ApprovedLabel}` label to create the sub-tasks and release them to the builder. " +
                "Editing the title or description discards this plan and triggers a new triage.",
                cancellationToken);
            plans.MarkPostedToJira(issue.Key, storedPlan.RequirementsHash!);
        }

        if (!hasApprovedLabel)
        {
            await ReportIgnoredAsync(
                issue.Key,
                $"its split plan is waiting for approval (add the \"{configuration.ApprovedLabel}\" label).",
                cancellationToken);
            return;
        }

        var triage = new TriageResult(
            TriageDecision.Split, [], string.Empty, proposal.Plan, proposal.Subtasks, []);
        await ApplySplitAsync(projectId, issue, triage, storedPlan.RequirementsHash!, cancellationToken);
    }

    private string BuildSplitProposalText(string parentKey, SplitProposal proposal)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine(proposal.Plan.Length == 0 ? "(No overall plan was provided.)" : proposal.Plan);
        text.AppendLine();
        text.AppendLine("Proposed sub-tasks (created and released only after approval):");
        for (var index = 0; index < proposal.Subtasks.Length; index++)
        {
            var subtask = proposal.Subtasks[index];
            text.AppendLine();
            text.AppendLine($"{index + 1}. {subtask.Title}");
            text.AppendLine(subtask.Description);
            text.AppendLine(subtask.DependsOn.Count == 0
                ? "Depends on: nothing"
                : $"Depends on: {string.Join(", ", subtask.DependsOn)}");
        }
        text.AppendLine();
        text.Append(BuildBranchInstructions(parentKey));
        return text.ToString();
    }

    internal static string BuildBranchInstructions(string parentKey)
    {
        var parentBranch = JiraWorkflowRules.ParentBranchName(parentKey);
        return "Branch and pull request rules for this sub-task:\n" +
            $"- The parent task {parentKey} uses the branch `{parentBranch}`. Create your branch off `{parentBranch}`, not off the default branch.\n" +
            $"- Open your pull request with `{parentBranch}` as the base branch, so it merges this sub-task into the parent task branch.\n" +
            $"- The full, approved plan is written in the comments of {parentKey}.";
    }

    private async Task CompleteSplitAsync(
        string issueKey, string storedPlan, string requirementsHash, CancellationToken cancellationToken)
    {
        var state = ReadSplitState(storedPlan);
        await jira.AddCommentAsync(issueKey, BuildSplitComment(state), cancellationToken);
        plans.MarkPostedToJira(issueKey, requirementsHash);
        await ReleaseSubtasksAsync(issueKey, storedPlan, requirementsHash, cancellationToken);
    }

    internal Task ReportIgnoredAsync(string issueKey, string reason, CancellationToken cancellationToken)
    {
        AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Ignoring {issueKey}: {reason}");
        return IgnoredTaskNotifier.NotifyAsync(
            "aiAgent",
            issueKey,
            reason,
            jira.GetCommentsAsync,
            jira.AddCommentAsync,
            jira.AddLabelAsync,
            message => AgentLog.LogOutput(DFLogLevel.WARNING, "Planner", message),
            cancellationToken);
    }

    private Task ClearIgnoredLabelAsync(JiraIssue issue, CancellationToken cancellationToken) =>
        IgnoredTaskNotifier.ClearAsync(
            issue.Key,
            issue.Labels,
            jira.RemoveLabelAsync,
            message => AgentLog.LogOutput(DFLogLevel.WARNING, "Planner", message),
            cancellationToken);

    private async Task ReleaseSubtasksAsync(
        string parentKey, string storedPlan, string requirementsHash, CancellationToken cancellationToken)
    {
        var parent = await jira.GetIssueAsync(parentKey, cancellationToken);
        if (JiraWorkflowRules.OpenBlockers(parent.Blockers, configuration.DoneStatus).Count > 0)
        {
            return;
        }

        var state = ReadSplitState(storedPlan);
        var allSubtasksDone = true;
        foreach (var subtask in state.Subtasks)
        {
            var current = await jira.GetIssueAsync(subtask.Key, cancellationToken);
            var isDone = string.Equals(
                current.StatusName, configuration.DoneStatus, StringComparison.OrdinalIgnoreCase);
            allSubtasksDone &= isDone && !current.Labels.Contains(configuration.FailureLabel);
            if (isDone ||
                current.Labels.Contains(configuration.AnalyzedLabel) ||
                current.Labels.Contains(configuration.FailureLabel) ||
                current.Labels.Contains(configuration.WorkerPickupLabel))
            {
                continue;
            }

            // Open "blocked by" links (also ones added by people) hold the sub-task back as well.
            var ready = JiraWorkflowRules.OpenBlockers(current.Blockers, configuration.DoneStatus).Count == 0;
            foreach (var dependency in subtask.DependsOn)
            {
                var dependencyIssue = await jira.GetIssueAsync(dependency, cancellationToken);
                if (!string.Equals(dependencyIssue.StatusName, configuration.DoneStatus, StringComparison.OrdinalIgnoreCase))
                {
                    ready = false;
                    break;
                }
            }

            if (!ready)
            {
                continue;
            }

            var storedSubtaskPlan = plans.Find(subtask.Key);
            if (storedSubtaskPlan is null || !storedSubtaskPlan.IsCurrent(
                current.Summary, current.Description, configuration.GitHubRepositoryUrl))
            {
                if (!string.Equals(current.StatusName, configuration.SelectedStatus, StringComparison.OrdinalIgnoreCase))
                {
                    await jira.TransitionToAsync(subtask.Key, configuration.SelectedStatus, cancellationToken);
                }
                continue;
            }
            if (!storedSubtaskPlan.PostedToJira ||
                TriageResult.ReadMarker(storedSubtaskPlan.Plan) is not null ||
                IsSplitProposal(storedSubtaskPlan.Plan) ||
                current.Labels.Contains(configuration.ApprovalLabel) ||
                current.Labels.Contains(configuration.ClarificationLabel))
            {
                continue;
            }
            if (IsDependencyHold(storedSubtaskPlan.Plan))
            {
                var dependencyHold = ReadDependencyHold(storedSubtaskPlan.Plan);
                plans.ReplacePlan(
                    subtask.Key,
                    storedSubtaskPlan.RequirementsHash!,
                    dependencyHold.Plan);
            }
            if (!string.Equals(current.StatusName, configuration.SelectedStatus, StringComparison.OrdinalIgnoreCase))
            {
                await jira.TransitionToAsync(subtask.Key, configuration.SelectedStatus, cancellationToken);
            }
            if (configuration.PickupLabel != configuration.AnalyzedLabel)
            {
                await jira.AddLabelAsync(subtask.Key, configuration.PickupLabel, cancellationToken);
            }
            await jira.AddLabelAsync(subtask.Key, configuration.AnalyzedLabel, cancellationToken);
            AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"Released sub-task {subtask.Key} to the builder.");
        }

        if (!allSubtasksDone)
        {
            return;
        }

        var parentBranch = JiraWorkflowRules.ParentBranchName(parentKey);
        var pullRequestUrl = state.PullRequestUrl;
        if (pullRequestUrl is null)
        {
            if (createParentPullRequest is null)
            {
                throw new InvalidOperationException("No parent pull request creator is configured.");
            }

            pullRequestUrl = await createParentPullRequest(
                configuration, parentBranch, parentKey, parent.Summary, cancellationToken);
            state = state with { PullRequestUrl = pullRequestUrl };
            plans.ReplacePlan(
                parentKey,
                requirementsHash,
                ManagerPlanMarker(TriageDecision.Split, JsonSerializer.Serialize(state)));
        }

        var completionComment =
            $"All sub-tasks are complete. The parent-to-default pull request is ready: {pullRequestUrl}";
        var comments = await jira.GetCommentsAsync(parentKey, cancellationToken);
        if (!comments.Any(comment => comment.Contains(pullRequestUrl, StringComparison.Ordinal)))
        {
            await jira.AddCommentAsync(parentKey, completionComment, cancellationToken);
        }

        // The planner runs every cycle: only move the parent when it is not already in review or done.
        if (string.Equals(parent.StatusName, TaskFlowSteps.InReview, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parent.StatusName, configuration.DoneStatus, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await jira.TransitionToAsync(parentKey, TaskFlowSteps.InReview, cancellationToken);
            AgentLog.LogOutput(DFLogLevel.INFO, "Planner", $"All sub-tasks of {parentKey} are done; moved it to review.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            AgentLog.LogOutput(
                DFLogLevel.WARNING, "Planner", $"Could not move {parentKey} to {TaskFlowSteps.InReview}: {exception.Message}");
        }
    }

    private void SaveTriaged(
        long projectId, JiraIssue issue, TriageDecision decision, string text, string requirementsHash) =>
        plans.Save(projectId, issue.Key, ManagerPlanMarker(decision, text), requirementsHash, issue.UpdatedAt);

    private static string ManagerPlanMarker(TriageDecision decision, string text) =>
        $"{TriageResult.MarkerFor(decision)}\n{text}";

    private const string SplitProposalMarker = "[triage:split_proposal]";

    private static bool IsSplitProposal(string plan) =>
        plan.StartsWith(SplitProposalMarker, StringComparison.Ordinal);

    private static SplitProposal ReadSplitProposal(string plan) =>
        JsonSerializer.Deserialize<SplitProposal>(plan[SplitProposalMarker.Length..].TrimStart('\r', '\n'))
            ?? throw new InvalidDataException("The stored split proposal is invalid.");

    private const string DependencyHoldMarker = "[triage:dependency_hold]";

    private static string DependencyHoldPlan(string plan, string[] dependencies) =>
        $"{DependencyHoldMarker}\n{JsonSerializer.Serialize(new DependencyHoldState(plan, dependencies))}";

    private static bool IsDependencyHold(string plan) =>
        plan.StartsWith(DependencyHoldMarker, StringComparison.Ordinal);

    private static DependencyHoldState ReadDependencyHold(string plan) =>
        JsonSerializer.Deserialize<DependencyHoldState>(plan[DependencyHoldMarker.Length..].TrimStart('\r', '\n'))
            ?? throw new InvalidDataException("The stored dependency hold is invalid.");

    private static SplitState ReadSplitState(string storedPlan) =>
        JsonSerializer.Deserialize<SplitState>(TriageResult.StripMarker(storedPlan))
            ?? throw new InvalidDataException("The stored split state is invalid.");

    private string BuildSplitComment(SplitState state)
    {
        var listing = string.Join("\n", state.Subtasks.Select((subtask, index) =>
            $"{index + 1}. {subtask.Key} {subtask.Title}" +
            (subtask.DependsOn.Length == 0 ? " (no dependencies)" : $" (after {string.Join(", ", subtask.DependsOn)})")));
        var intro = state.Plan.Length == 0 ? string.Empty : state.Plan + "\n\n";
        return $"{intro}The task was split into sub-tasks. Execution order:\n\n{listing}\n\n" +
            $"Sub-tasks without open dependencies are moved to {configuration.SelectedStatus} for the worker. " +
            $"The others are released when all their dependencies reach {configuration.DoneStatus}.";
    }

    private sealed record SplitProposal(string Plan, TriageSubtask[] Subtasks);

    private sealed record RequestedTask(
        string Title, string Description, string[] DependsOn, string? Key, string? CorrelationId);

    private sealed record CreateTasksState(string Plan, RequestedTask[] Tasks);

    private sealed record DependencyHoldState(string Plan, string[] Dependencies);

    private sealed record SplitSubtask(string Key, string Title, string[] DependsOn);

    private sealed record SplitState(string Plan, SplitSubtask[] Subtasks)
    {
        public string? PullRequestUrl { get; init; }
    }

    /// <summary>Why a freshly generated plan must be discarded, or null when the issue is unchanged.</summary>
    private string? DiscardReason(JiraIssue issue, JiraIssue latest, string requirementsHash)
    {
        if (latest.Labels.Contains(configuration.WorkerPickupLabel))
        {
            return $"it got the \"{configuration.WorkerPickupLabel}\" label";
        }

        if (latest.Labels.Contains(configuration.FailureLabel))
        {
            return $"it got the \"{configuration.FailureLabel}\" label";
        }

        if (!string.Equals(latest.StatusName, issue.StatusName, StringComparison.Ordinal))
        {
            return $"the status changed from \"{issue.StatusName}\" to \"{latest.StatusName}\"";
        }

        if (ManagerPlan.Fingerprint(latest.Summary, latest.Description, configuration.GitHubRepositoryUrl) != requirementsHash)
        {
            return string.Equals(latest.Summary, issue.Summary, StringComparison.Ordinal)
                ? "the description changed"
                : "the summary changed";
        }

        return null;
    }
}
