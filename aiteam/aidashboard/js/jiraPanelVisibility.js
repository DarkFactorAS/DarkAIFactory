// True when the whole Jira issues panel should be hidden: Jira disabled, or enabled with 0 visible issues (also after
// the project filter). A load error keeps the panel so failures are not hidden silently.
export function shouldHideJiraPanel(data, error, visibleCount) {
  if (error) return false;
  return !data?.enabled || visibleCount === 0;
}
