export const TASK_SORT_STORAGE_KEY = "aidashboard.aiTaskSort";
export const TASK_SORT_MODES = ["id", "status"];
export const DEFAULT_TASK_SORT_MODE = "id";

// A missing or invalid value falls back to "id".
export function normalizeTaskSortMode(value) {
  return TASK_SORT_MODES.includes(value) ? value : DEFAULT_TASK_SORT_MODE;
}

export function readStoredTaskSortMode() {
  try {
    return normalizeTaskSortMode(window.localStorage.getItem(TASK_SORT_STORAGE_KEY));
  } catch {
    return DEFAULT_TASK_SORT_MODE;
  }
}

export function storeTaskSortMode(mode) {
  try {
    window.localStorage.setItem(TASK_SORT_STORAGE_KEY, normalizeTaskSortMode(mode));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}
