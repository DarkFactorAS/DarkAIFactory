// DFAI-347: colour classes for the status chip of a subtask in the parent card's subtask list.
// Completed (done category / "Done") = green, "In Review" / "In Progress" = yellow, everything else = slate.
export function subtaskStatusClass(sub) {
  const name = String(sub?.status ?? "").trim().toLowerCase();
  // statusKey is the stable canonical workflow key; display names can be customized.
  const key = String(sub?.statusKey ?? "").trim().toLowerCase().replace(/[\s_-]+/g, "");
  if (sub?.done || key === "done" || name === "done") return "bg-green-100 text-green-800 dark:bg-green-900 dark:text-green-200";
  if (key === "inreview" || key === "inprogress" || name === "in review" || name === "in progress") return "bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200";
  return "bg-slate-100 dark:bg-slate-700";
}

// DFAI-349: chip text. An In Review subtask that has the merge-requested flag shows "Merge requested".
// DFAI-401: shared helpers (also used by taskSort.js).
export function normalizeStatusKey(value) {
  return typeof value === "string" ? value.trim().toLowerCase().replace(/[\s_-]+/g, "") : "";
}

export function isMergeRequested(sub, mergeRequestedLabel = "aiagent-merge-requested", requestedKeys = []) {
  const wanted = String(mergeRequestedLabel ?? "").toLowerCase();
  return (
    (!!wanted && (Array.isArray(sub?.flags) ? sub.flags : []).some((f) => String(f).toLowerCase() === wanted)) ||
    requestedKeys.includes(sub?.key)
  );
}

export function subtaskStatusLabel(sub, mergeRequestedLabel = "aiagent-merge-requested", requestedKeys = []) {
  const name = String(sub?.status ?? "").trim().toLowerCase();
  const key = normalizeStatusKey(sub?.statusKey);
  const inReview = key === "inreview" || name === "in review";
  return inReview && isMergeRequested(sub, mergeRequestedLabel, requestedKeys) ? "Merge requested" : sub?.status;
}

// DFAI-352: colour of the parent card's subtask badge. 0 done = grey, partially done = yellow/orange, all done = green.
// Uses the raw counts (not the rounded percentage) so 1 of 300 is not grey and 299 of 300 is not green.
// A subtask is started when it is not done and its status is not To Do / Backlog / empty.
export function hasStartedSubtask(subtasks) {
  if (!Array.isArray(subtasks)) return false;
  const norm = (v) => String(v ?? "").trim().toLowerCase().replace(/[^a-z0-9]/g, "");
  return subtasks.some((sub) => {
    if (!sub || sub.done) return false;
    const key = norm(sub.statusKey) || norm(sub.status);
    return key !== "" && key !== "done" && key !== "todo" && key !== "backlog";
  });
}

const BADGE_GREY = "bg-slate-100 text-slate-700 dark:bg-slate-700 dark:text-slate-200";
const BADGE_GREEN = "bg-green-100 text-green-800 dark:bg-green-900 dark:text-green-200";
const BADGE_ORANGE = "bg-orange-100 text-orange-800 dark:bg-orange-900 dark:text-orange-200";

// DFAI-400: 0 done but at least one subtask started = purple.
export function subtaskBadgeClass(done, total, subtasks = []) {
  const d = Number(done) || 0;
  const t = Number(total) || 0;
  if (d <= 0 && hasStartedSubtask(subtasks)) return "bg-purple-100 text-purple-800 dark:bg-purple-900 dark:text-purple-200";
  if (d <= 0) return BADGE_GREY;
  if (t > 0 && d >= t) return BADGE_GREEN;
  return "bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200";
}

// DFAI-450: chip colour of the small-view % label. 0/invalid = grey, 0 < pct < 100 = orange, 100 = green. No purple state.
export function smallViewPctBadgeClass(pct) {
  const p = typeof pct === "string" && pct.trim() === "" ? NaN : Number(pct);
  if (!Number.isFinite(p) || p <= 0) return BADGE_GREY;
  return p >= 100 ? BADGE_GREEN : BADGE_ORANGE;
}
