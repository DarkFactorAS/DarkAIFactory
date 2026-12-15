export const FILTERS_COLLAPSED_STORAGE_KEY = "aidashboard.filtersCollapsed";

// Only the exact string "true" means collapsed; anything else (missing, invalid, storage error) is open.
export function readStoredFiltersCollapsed() {
  try {
    return window.localStorage.getItem(FILTERS_COLLAPSED_STORAGE_KEY) === "true";
  } catch {
    return false;
  }
}

export function storeFiltersCollapsed(collapsed) {
  try {
    window.localStorage.setItem(FILTERS_COLLAPSED_STORAGE_KEY, String(Boolean(collapsed)));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}
