export const DEFAULT_WAITING_ALERT_MINUTES = 60;

// DFAI-447: formats the wait ("45m", "2h 15m", "3d 4h") and tells whether it is strictly over the threshold.
// Returns null when waitingSince is missing or unparsable.
export function waitingDuration(waitingSince, now, thresholdMinutes) {
  if (!waitingSince) return null;
  const since = new Date(waitingSince).getTime();
  const current = now instanceof Date ? now.getTime() : Number(now);
  if (!Number.isFinite(since) || !Number.isFinite(current)) return null;
  const minutes = Math.max(0, Math.floor((current - since) / 60000));
  const threshold = Number.isFinite(Number(thresholdMinutes)) && thresholdMinutes !== null
    ? Number(thresholdMinutes)
    : DEFAULT_WAITING_ALERT_MINUTES;
  const days = Math.floor(minutes / 1440);
  const hours = Math.floor((minutes % 1440) / 60);
  const mins = minutes % 60;
  const text = days > 0 ? `${days}d ${hours}h` : hours > 0 ? `${hours}h ${mins}m` : `${mins}m`;
  return { text, overThreshold: minutes > threshold };
}

export const STUCK_TASK_TOOLTIP = "This task has been taking a long time to finish, need investigation?";

// DFAI-537: the stuck icon is shown only for stuck tasks that do not already show the normal waiting icon.
export function showStuckIcon(stuck, waitingShown) {
  return stuck === true && !waitingShown;
}
