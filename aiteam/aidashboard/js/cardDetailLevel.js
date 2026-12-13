export const CARD_DETAIL_LEVEL_STORAGE_KEY = "aidashboard.cardDetailLevel";
export const CARD_DETAIL_LEVELS = ["full", "medium", "small"];
export const DEFAULT_CARD_DETAIL_LEVEL = "full";

// An unknown or invalid value falls back to Full.
export function normalizeDetailLevel(value) {
  return CARD_DETAIL_LEVELS.includes(value) ? value : DEFAULT_CARD_DETAIL_LEVEL;
}

export function readStoredDetailLevel() {
  try {
    return normalizeDetailLevel(window.localStorage.getItem(CARD_DETAIL_LEVEL_STORAGE_KEY));
  } catch {
    return DEFAULT_CARD_DETAIL_LEVEL;
  }
}

export function storeDetailLevel(level) {
  try {
    window.localStorage.setItem(CARD_DETAIL_LEVEL_STORAGE_KEY, normalizeDetailLevel(level));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}

// What each level shows on a card. Badges, review counts and error lines are shown at every level.
export function detailLevelLayout(level) {
  switch (normalizeDetailLevel(level)) {
    case "medium":
      return { level: "medium", jiraKey: true, description: true, editIcon: true, lines: 3 };
    case "small":
      return { level: "small", jiraKey: false, description: false, editIcon: false, lines: 1 };
    default:
      return { level: "full", jiraKey: true, description: true, editIcon: true, lines: 0 };
  }
}

// Trims the title and caps it at `max` characters; appends "…" when it was cut.
export function truncateTitle(summary, max = 20) {
  const chars = Array.from(String(summary ?? "").trim());
  return chars.length <= max ? chars.join("") : `${chars.slice(0, max).join("")}…`;
}
