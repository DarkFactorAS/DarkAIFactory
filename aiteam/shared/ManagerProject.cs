namespace AiTeam.Configuration;

/// <summary>ProjectKey is the identity; JiraProjectKey is optional and only used for Jira calls.</summary>
internal sealed record ManagerProject(long Id, string ProjectKey, string TargetRepositoryUrl, string? JiraProjectKey = null);
