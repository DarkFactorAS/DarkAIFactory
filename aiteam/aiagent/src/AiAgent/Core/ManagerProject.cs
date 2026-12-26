namespace AiAgent.Core;

/// <summary>ProjectKey is the identity; JiraProjectKey is optional and only used for Jira calls.</summary>
internal sealed record ManagerProject(
    long Id, string ProjectKey, string TargetRepositoryUrl, bool AutoMerge = false, string? JiraProjectKey = null, string? WebsiteUrl = null, bool ReviewEnabled = true, bool SubTaskReviewEnabled = false)
{
    public bool HasJira => !string.IsNullOrWhiteSpace(JiraProjectKey);
}
