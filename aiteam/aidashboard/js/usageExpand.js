// Pure helpers deciding whether the usage panel is expanded. No React imports.

export const USAGE_EXPAND_PERCENT = 80;

// Highest non-null percent across all providers' meters, or null when there is none.
export function maxPercent(providers) {
  let max = null;
  for (const p of Array.isArray(providers) ? providers : []) {
    for (const m of p?.meters ?? []) {
      const v = m?.percent;
      if (typeof v === "number" && !Number.isNaN(v) && (max === null || v > max)) max = v;
    }
  }
  return max;
}

// The user's explicit choice (boolean) wins; otherwise expand when any meter has reached the threshold.
export function isUsageExpanded(providers, userChoice) {
  if (typeof userChoice === "boolean") return userChoice;
  const max = maxPercent(providers);
  return max != null && max >= USAGE_EXPAND_PERCENT;
}
