// DFAI-354: whether a parent card's subtask list is expanded.
// A user override (true/false) wins; otherwise the list is open when the completed percentage is above 0.
export function subtaskPercent(done, total) {
  const t = Number(total);
  if (!(t > 0)) return 0;
  return Math.round((Number(done) / t) * 100);
}

export function isSubtasksOpen(task, overrides) {
  const k = String(task?.key ?? "").toLowerCase();
  if (overrides && overrides.has(k)) return !!overrides.get(k);
  return subtaskPercent(task?.subtaskDone, task?.subtaskTotal) > 0;
}
