const has = (flags, flag) =>
  !!flag && (flags ?? []).some((f) => String(f).toLowerCase() === String(flag).toLowerCase());

// DFAI-343: true when every tracked review comment is solved (x/x) but the Merge button is not available, i.e. the
// ready-to-merge label is missing or the failed label is on. Review counts are only set for tasks in the InReview
// step, so a non-zero total implies that step. Tasks with a merge already requested never show it.
export function needsCloserLookBadge(task, labels) {
  const total = Number(task?.reviewTotal ?? 0);
  if (!(total > 0) || Number(task?.reviewResolved ?? 0) !== total) return false;
  const flags = task.labels ?? task.flags ?? [];
  if (has(flags, labels?.mergeRequestedLabel)) return false;
  const mergeButtonShown = has(flags, labels?.readyToMergeLabel) && !has(flags, labels?.failureLabel);
  return !mergeButtonShown;
}
