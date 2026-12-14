// Must match the default poll_interval_seconds in the DB migration (AgentTablesPatcher);
// the UI cannot read the DB default.
export const DEFAULT_POLL_INTERVAL_SECONDS = 30;
export const MIN_POLL_INTERVAL_SECONDS = 5;
export const MAX_POLL_INTERVAL_SECONDS = 86400;

export const POLL_INTERVAL_UNITS = [
  { key: "seconds", label: "seconds", factor: 1 },
  { key: "minutes", label: "minutes", factor: 60 },
  { key: "hours", label: "hours", factor: 3600 },
];

// Converts stored seconds to the largest unit that divides the value evenly.
export function secondsToPollInterval(seconds) {
  const total = Number.isInteger(seconds) ? seconds : DEFAULT_POLL_INTERVAL_SECONDS;
  const unit = [...POLL_INTERVAL_UNITS].reverse().find((u) => total > 0 && total % u.factor === 0) ?? POLL_INTERVAL_UNITS[0];
  return { value: String(total / unit.factor), unit: unit.key };
}

export function pollIntervalToSeconds(value, unitKey) {
  const unit = POLL_INTERVAL_UNITS.find((u) => u.key === unitKey) ?? POLL_INTERVAL_UNITS[0];
  const text = String(value).trim();
  if (text === "") return NaN;
  return Number(text) * unit.factor;
}

// Returns an error message, or null when the interval is valid.
export function validatePollInterval(value, unitKey) {
  const seconds = pollIntervalToSeconds(value, unitKey);
  if (!Number.isInteger(seconds) || seconds < MIN_POLL_INTERVAL_SECONDS || seconds > MAX_POLL_INTERVAL_SECONDS) {
    return `Poll interval must be a whole number of seconds between ${MIN_POLL_INTERVAL_SECONDS} and ${MAX_POLL_INTERVAL_SECONDS} (5 s–24 h).`;
  }
  return null;
}
