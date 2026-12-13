using AiAgent.Core;
using AiAgent.Metrics;
using AiAgent.Providers;
using AiAgent.Repositories;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Capabilities.Planning;

/// <summary>Produces plans (runner in 'plan' mode) and the git/GitHub side effects planning needs.</summary>
internal interface IPlanningRunner
{
    Task<string> GeneratePlanAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        JiraIssue issue, CancellationToken cancellationToken);

    /// <summary>Runs the tech lead in read-only mode and returns its reply to the discussion comment.</summary>
    Task<string> DiscussAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        JiraIssue issue, CancellationToken cancellationToken);

    Task<string> CreateParentPullRequestAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration,
        string headBranch, string issueKey, string summary, CancellationToken cancellationToken);
}

/// <summary>
/// Planning capability: triages and plans Jira issues of the agent's projects, stores the plan with the
/// requirements fingerprint in agent_plans, posts it to Jira and labels the issue for the Builder.
/// Must not share projects with a running manager-agent (see README).
/// </summary>
internal sealed class PlanningCapability(
    Func<IntegrationSettings> loadSettings,
    Func<WorkflowLabels> loadLabels,
    Func<IReadOnlyList<ManagerProject>> loadProjects,
    IAgentPlanRepository plans,
    Func<IntegrationSettings, IPlanningTasks> createJira,
    IPlanningRunner runner,
    AiAgent.Metrics.IAgentRunRecorder? recorder = null) : IAgentCapability
{
    public const string AgentName = "aiagent";

    /// <summary>Set after a tech discussion reply so the task waits for the person's next comment.</summary>
    public const string WaitingLabel = "aiagent-tech-discussion-waiting";

    public AgentCapabilityKind Kind => AgentCapabilityKind.Planning;

    public async Task RunCycleAsync(AgentContext context, CancellationToken cancellationToken)
    {
        var keys = context.ProjectKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projects = loadProjects().Where(project => keys.Contains(project.JiraProjectKey.Trim())).ToList();
        if (projects.Count == 0)
        {
            return;
        }

        var settings = loadSettings();
        var labels = loadLabels();
        var jira = createJira(settings);
        try
        {
            foreach (var project in projects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await PlanProjectAsync(context, settings, labels, project, jira, cancellationToken);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    AgentLog.LogOutput(
                        DFLogLevel.ERROR, "Planning",
                        $"Planning project {project.JiraProjectKey} failed: {exception.Message}. Retrying next cycle.");
                }
            }
        }
        finally
        {
            (jira as IDisposable)?.Dispose();
        }
    }

    private async Task PlanProjectAsync(
        AgentContext context, IntegrationSettings settings, WorkflowLabels labels, ManagerProject project,
        IPlanningTasks jira, CancellationToken cancellationToken)
    {
        var configuration = PlanningConfiguration.Load(settings, project, labels);
        var record = (recorder ?? AiAgent.Metrics.NullAgentRunRecorder.Instance).Bind(context, Kind);
        // The run of the issue being planned; its row is only inserted when the LLM is called.
        var currentRun = new AsyncLocal<AiAgent.Metrics.IAgentRun?>();
        var planner = new AgentPlanner(
            configuration,
            new AgentPlanStore(plans, context.AgentId),
            jira,
            (issue, token) =>
            {
                currentRun.Value?.Begin();
                return runner.GeneratePlanAsync(context, settings, configuration, issue, token);
            },
            (config, head, key, summary, token) =>
                runner.CreateParentPullRequestAsync(context, settings, config, head, key, summary, token));
        var discussed = await DiscussAsync(context, settings, configuration, jira, record, cancellationToken);
        await planner.ReportExcludedIssuesAsync(project.JiraProjectKey, cancellationToken);
        foreach (var issue in await jira.SearchAsync(configuration.Query, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (discussed.Contains(issue.Key))
            {
                // The task was just discussed: the discussion never advances it, so it is not planned in this cycle.
                continue;
            }

            using var claim = context.ClaimLock.TryAcquire(context.AgentId, issue.Key);
            if (claim is null)
            {
                continue;
            }

            try
            {
                // Resume gate scoped to tasks that went through tech discussion: the waiting label is set after a
                // discussion reply and cleared once a person comments again.
                if (issue.Labels.Contains(WaitingLabel))
                {
                    var conversation = await jira.GetConversationAsync(issue.Key, cancellationToken);
                    var last = conversation.LastOrDefault(comment => !string.IsNullOrWhiteSpace(comment.Body));
                    if (last is null || last.AuthorType != TaskCommentAuthor.User)
                    {
                        continue;
                    }

                    await jira.RemoveLabelAsync(issue.Key, WaitingLabel, cancellationToken);
                }

                await record(issue.Key, async run =>
                {
                    currentRun.Value = run;
                    await planner.PlanAsync(project.Id, issue, cancellationToken, run);
                    run.Succeed();
                }, deferStart: true);
            }
            catch (RunnerBusyException exception)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, "Planning", $"Planning {issue.Key} deferred: {exception.Message}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(
                    DFLogLevel.ERROR, "Planning",
                    $"Planning {issue.Key} failed: {exception.Message}. Pausing automatic retries with the failure label.");
                try
                {
                    await jira.AddLabelAsync(issue.Key, configuration.FailureLabel, cancellationToken);
                    await jira.AddCommentAsync(
                        issue.Key,
                        $"aiAgent could not complete planning: {PlanningPrompts.LimitForComment(exception.Message)}\n\n" +
                        $"No code was implemented. Remove the `{configuration.FailureLabel}` label after resolving the failure to retry planning. " +
                        "Any saved plan will be reused.",
                        cancellationToken);
                }
                catch (Exception notification) when (!cancellationToken.IsCancellationRequested)
                {
                    AgentLog.LogOutput(
                        DFLogLevel.ERROR, "Planning",
                        $"Could not report planning failure for {issue.Key}: {notification.Message}");
                }
            }
        }
    }

    /// <summary>Replies to tasks with new tech discussion comments. The task never advances.</summary>
    private async Task<HashSet<string>> DiscussAsync(
        AgentContext context, IntegrationSettings settings, PlanningConfiguration configuration, IPlanningTasks jira,
        AiAgent.Metrics.RecordRun record, CancellationToken cancellationToken)
    {
        var discussed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in await jira.SearchAsync(TechDiscussion.BuildQuery(configuration), cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!candidate.Labels.Contains(TechDiscussion.Flag))
            {
                continue;
            }

            using var claim = context.ClaimLock.TryAcquire(context.AgentId, candidate.Key);
            if (claim is null)
            {
                continue;
            }

            discussed.Add(candidate.Key);
            try
            {
                await record(candidate.Key, async run =>
                {
                    await TechDiscussion.ReplyAsync(jira, candidate, (issue, token) =>
                    {
                        run.Begin();
                        return runner.DiscussAsync(context, settings, configuration, issue, token);
                    }, cancellationToken);
                    await jira.AddLabelAsync(candidate.Key, WaitingLabel, cancellationToken);
                    run.Succeed();
                }, true);
            }
            catch (RunnerBusyException exception)
            {
                AgentLog.LogOutput(DFLogLevel.INFO, "Planning", $"Discussion of {candidate.Key} deferred: {exception.Message}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AgentLog.LogOutput(
                    DFLogLevel.ERROR, "Planning",
                    $"Discussion of {candidate.Key} failed: {exception.Message}. Retrying next cycle.");
            }
        }

        return discussed;
    }
}
