// DFAI-347: colour classes for the status chip of a subtask in the parent card's subtask list.
// Completed (done category / "Done") = green, "In Review" / "In Progress" = yellow, everything else = slate.
export function subtaskStatusClass(sub) {
  const name = String(sub?.status ?? "").trim().toLowerCase();
  if (sub?.done || name === "done") return "bg-green-100 text-green-800 dark:bg-green-900 dark:text-green-200";
  if (name === "in review" || name === "in progress") return "bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200";
  return "bg-slate-100 dark:bg-slate-700";
}
