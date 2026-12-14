// State of a sparring task from its flags (see SparringFlags in shared/TaskStore.cs).
export const SPARRING_FLAG = "aiagent-sparring";
export const SPARRING_READY_FLAG = "aiagent-sparring-ready";
export const SPARRING_APPROVED_FLAG = "aiagent-sparring-approved";
export const TECH_DISCUSSION_FLAG = "aiagent-tech-discussion";

const STATUS_TEXT = {
  discussing: "Sparring with the Tech lead. Every comment goes to the discussion.",
  ready: "The Tech lead has no more questions. Approve the plan to create the sub-tasks, or comment to keep sparring.",
  approved: "Plan approved. The Tech lead creates the sub-tasks; they go straight to the builder.",
};

/**
 * Returns null for a normal task, otherwise { phase, canApprove, awaitingUser, text }. phase is "discussing" (the Tech lead still
 * has questions or has not answered the newest comment), "ready" (no more questions: Approve Plan is shown) or
 * "approved".
 * awaitingUser is true while the task waits for the user (not approved, no tech-discussion flag).
 */
export function sparringState(flags) {
  const set = new Set((flags ?? []).map((f) => String(f).toLowerCase()));
  if (!set.has(SPARRING_FLAG)) return null;
  const phase = set.has(SPARRING_APPROVED_FLAG)
    ? "approved"
    : set.has(SPARRING_READY_FLAG) && !set.has(TECH_DISCUSSION_FLAG)
      ? "ready"
      : "discussing";
  return {
    phase,
    canApprove: phase === "ready",
    awaitingUser: phase !== "approved" && !set.has(TECH_DISCUSSION_FLAG),
    text: STATUS_TEXT[phase],
  };
}
