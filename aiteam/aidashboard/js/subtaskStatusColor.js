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
export function subtaskStatusLabel(sub, mergeRequestedLabel = "aiagent-merge-requested", requestedKeys = []) {
  const name = String(sub?.status ?? "").trim().toLowerCase();
  const key = String(sub?.statusKey ?? "").trim().toLowerCase().replace(/[\s_-]+/g, "");
  const inReview = key === "inreview" || name === "in review";
  const wanted = String(mergeRequestedLabel ?? "").toLowerCase();
  const requested =
    (!!wanted && (sub?.flags ?? []).some((f) => String(f).toLowerCase() === wanted)) ||
    requestedKeys.includes(sub?.key);
  return inReview && requested ? "Merge requested" : sub?.status;
}
