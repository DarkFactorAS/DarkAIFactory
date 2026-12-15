import { isReviewStuck } from "./reviewStuck.js";

const has = (flags, flag) =>
  !!flag && (flags ?? []).some((f) => String(f).toLowerCase() === String(flag).toLowerCase());

// DFAI-424: a card needs the user's input when it awaits approval, it is a sparring task waiting for the user
// (sparring && !techDiscussion && !approved, whether or not the plan is ready), it carries the "needs a closer look"
// label, or the Review agent gave up on a review comment ("review stuck", also set on the parent task).
// DFAI-541: a task in a Done step never waits for input, whatever its flags say.
export function waitingForInput(labels, approvalLabels, awaitingUser, done = false) {
  if (done) return false;
  return (
    has(labels, approvalLabels?.approvalLabel) ||
    has(labels, approvalLabels?.needsCloserLookLabel) ||
    isReviewStuck(labels, approvalLabels) ||
    !!awaitingUser
  );
}
