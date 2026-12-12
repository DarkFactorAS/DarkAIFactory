namespace AiAgent.Core;

internal sealed record ManagerProject(long Id, string JiraProjectKey, string TargetRepositoryUrl, bool AutoMerge = false);
