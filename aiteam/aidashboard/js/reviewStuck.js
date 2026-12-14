// Flag the Review agent sets when it gave up on a review comment (attempts used up, or the fix had to touch other
// files). It is also set on the parent task of a stuck sub-task. /api/tasks/config sends it as reviewStuckLabel.
export const REVIEW_STUCK_LABEL = "aiagent-review-stuck";

export function isReviewStuck(flags, labels) {
  const flag = labels?.reviewStuckLabel || REVIEW_STUCK_LABEL;
  return (flags ?? []).some((f) => String(f).toLowerCase() === flag.toLowerCase());
}
