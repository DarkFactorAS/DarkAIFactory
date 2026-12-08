using AiAgent.Core;

namespace AiAgent.Capabilities.Builder;

/// <summary>GitHub, flow step and flag configuration of the Builder for one cycle. Statuses are flow step keys.</summary>
internal sealed record BuilderSettings(
    string GitHubRepositoryToken,
    string AgentGitHubToken,
    string SelectedStatus,
    string PickupLabel,
    string FailureLabel,
    string AnalyzedLabel,
    string IgnoredLabel,
    string InProgressStatus = TaskFlowSteps.InProgress,
    string InReviewStatus = TaskFlowSteps.InReview,
    string DoneStatus = TaskFlowSteps.Done)
{
    public static BuilderSettings Load(IntegrationSettings settings, WorkflowLabels labels)
    {
        string Label(string key)
        {
            var label = labels.Get(key);
            return label.Any(char.IsWhiteSpace)
                ? throw new InvalidOperationException($"{key} must be a flag key without whitespace.")
                : label;
        }

        string Required(string? value, string name) => string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"Required database setting {name} is not set.")
            : value.Trim();

        return new BuilderSettings(
            Required(settings.GitHub.GitHubRepositoryToken, "GitHub.GitHubRepositoryToken"),
            settings.GitHub.AgentGitHubToken,
            TaskFlowSteps.Selected,
            Label("PickupLabel"), Label("FailureLabel"), Label("AnalyzedLabel"), Label("IgnoredLabel"));
    }
}
