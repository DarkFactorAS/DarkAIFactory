using AiAgent.Core;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>Configuration of the ScrumMaster for one cycle: the flow steps from the database and the workflow flags.</summary>
public sealed record ScrumMasterConfig(
    IReadOnlyList<TaskFlowStep> Steps,
    string GitHubToken,
    string IgnoredLabel,
    string FailureLabel,
    string DoneStep = TaskFlowSteps.Done)
{
    public static ScrumMasterConfig From(
        IReadOnlyList<TaskFlowStep> steps, IntegrationSettings settings, WorkflowLabels labels) =>
        new(
            steps,
            settings.GitHub.GitHubRepositoryToken.Trim(),
            labels.GetOrDefault("IgnoredLabel", "aiagent-ignored"),
            labels.GetOrDefault("FailureLabel", "aiagent-failed"));

    /// <summary>Steps the ScrumMaster moves tasks out of on its own, with a target step that exists.</summary>
    public IEnumerable<(TaskFlowStep Source, string Target, TaskAutoAdvance When)> AutomaticMoves =>
        Steps
            .Where(step => step.AutoAdvanceWhen is not null && !string.IsNullOrWhiteSpace(step.AutoAdvanceTo) &&
                           step.AutoAdvanceTo != step.Key &&
                           Steps.Any(target => target.Key == step.AutoAdvanceTo))
            .Select(step => (step, step.AutoAdvanceTo!, step.AutoAdvanceWhen!.Value));
}
