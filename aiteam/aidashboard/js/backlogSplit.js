// DFAI-505: splits the active AI tasks into the left-column Backlog panel and the center list.
// Backlog = parent (master) tasks, i.e. without parentKey, whose statusKey is 'Backlog'.
// Their descendants are removed from the center list too, so each task is shown in exactly one place
// (the panel card lists the subtasks itself). Order within each list is preserved.
export function splitBacklog(items) {
  const list = items ?? [];
  const lower = (k) => String(k).toLowerCase();
  const isBacklogParent = (t) => !t.parentKey && t.statusKey === "Backlog";
  const backlog = list.filter(isBacklogParent);
  const backlogKeys = new Set(backlog.map((t) => lower(t.key)));
  const parentOf = new Map();
  for (const t of list) if (t.parentKey && !parentOf.has(lower(t.key))) parentOf.set(lower(t.key), lower(t.parentKey));
  const underBacklog = (t) => {
    const seen = new Set([lower(t.key)]);
    let cur = parentOf.get(lower(t.key));
    while (cur && !seen.has(cur)) {
      if (backlogKeys.has(cur)) return true;
      seen.add(cur);
      cur = parentOf.get(cur);
    }
    return false;
  };
  const center = list.filter((t) => !isBacklogParent(t) && !underBacklog(t));
  return { backlog, center };
}
