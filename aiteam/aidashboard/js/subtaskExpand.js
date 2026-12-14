// DFAI-354: whether a parent card's subtask list is expanded.
// A user override (true/false) wins; otherwise the list is open when the completed percentage is above 0.
// The percentage is computed server-side (ActiveAiTask.SubtaskPercent, serialized as `subtaskPercent`).
export function subtaskPercent(task) {
  const p = Number(task?.subtaskPercent);
  return Number.isFinite(p) ? p : 0;
}

export function isSubtasksOpen(task, overrides) {
  const k = String(task?.key ?? "").toLowerCase();
  if (overrides && overrides.has(k)) return !!overrides.get(k);
  return subtaskPercent(task) > 0;
}
