// Pure helpers for filtering Jira issues by the global dashboard project filter.

export function jiraProjectOf(key) {
  const text = String(key);
  const dash = text.lastIndexOf("-");
  return (dash > 0 ? text.slice(0, dash) : text).toUpperCase();
}

// Dashboard project keys of an issue. Falls back to the Jira key prefix when an older backend sends no projectKeys.
export function issueProjectKeys(issue) {
  return Array.isArray(issue?.projectKeys) ? issue.projectKeys : [jiraProjectOf(issue?.key)];
}

export function isIssueVisible(issue, isSelected) {
  return issueProjectKeys(issue).some((key) => isSelected(key));
}

export function filterVisibleIssues(issues, isSelected) {
  return issues.filter((issue) => isIssueVisible(issue, isSelected));
}

// Only unambiguous issues can be connected: the connect endpoint rejects (409) issues mapped to several projects.
export function isConnectCandidate(task, issue) {
  const taskKey = task?.projectKey?.toUpperCase();
  const keys = issueProjectKeys(issue);
  return !!taskKey && keys.length === 1 && String(keys[0]).toUpperCase() === taskKey;
}

// URL of the Jira issues endpoint; hidden dashboard project keys are excluded server-side before the issue cap.
export function jiraIssuesUrl(hiddenKeys) {
  return hiddenKeys.length === 0
    ? "/api/jira/issues"
    : `/api/jira/issues?hiddenProjects=${encodeURIComponent(hiddenKeys.join(","))}`;
}
