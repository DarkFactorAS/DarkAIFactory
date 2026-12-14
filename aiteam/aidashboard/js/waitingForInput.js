const has = (flags, flag) =>
  !!flag && (flags ?? []).some((f) => String(f).toLowerCase() === String(flag).toLowerCase());

// DFAI-424: a card needs the user's input when it awaits approval, sparring can be approved, or it carries the
// "needs a closer look" label.
export function waitingForInput(labels, approvalLabels, awaitingUser) {
  return (
    has(labels, approvalLabels?.approvalLabel) ||
    has(labels, approvalLabels?.needsCloserLookLabel) ||
    !!awaitingUser
  );
}
