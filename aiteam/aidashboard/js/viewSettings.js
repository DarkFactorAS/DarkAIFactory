import { DEFAULT_LAYOUT } from "./widgetLayout.js";

export const VIEW_SETTINGS_STORAGE_KEY = "aidashboard.viewSettings";

export const VIEW_SECTIONS = [
  { id: "filters", label: "Filters" },
  { id: "agents", label: "Agents" },
  { id: "backlog", label: "Backlog" },
  { id: "templates", label: "Templates" },
  { id: "jira", label: "Jira issues" },
  { id: "orbs", label: "Model orbs" },
  { id: "usage", label: "AI usage" },
  { id: "completed", label: "Completed tasks" },
  { id: "projectLinks", label: "Project websites" },
];

export const LEFT_SECTIONS = ["filters", "agents", "backlog", "templates", "jira", "orbs"];
export const RIGHT_SECTIONS = ["usage", "completed", "projectLinks"];

export function defaultViewSettings() {
  return Object.fromEntries(VIEW_SECTIONS.map(({ id }) => [id, true]));
}

// Booleans are kept per id; anything else (or a non-object input) falls back to visible.
export function normalizeViewSettings(value) {
  const source = value !== null && typeof value === "object" && !Array.isArray(value) ? value : {};
  return Object.fromEntries(
    VIEW_SECTIONS.map(({ id }) => [id, typeof source[id] === "boolean" ? source[id] : true]),
  );
}

export function readStoredViewSettings() {
  try {
    const raw = window.localStorage.getItem(VIEW_SETTINGS_STORAGE_KEY);
    if (raw === null) return defaultViewSettings();
    return normalizeViewSettings(JSON.parse(raw));
  } catch {
    return defaultViewSettings();
  }
}

export function storeViewSettings(visibility) {
  try {
    window.localStorage.setItem(VIEW_SETTINGS_STORAGE_KEY, JSON.stringify(normalizeViewSettings(visibility)));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}

// Layout widget ids map to visibility keys; "backlog" covers both Backlog and Templates.
export function isWidgetVisible(visibility, id) {
  const v = normalizeViewSettings(visibility);
  if (id === "backlog") return v.backlog || v.templates;
  return v[id] === true;
}

function columnVisible(visibility, ids) {
  return ids.some((id) => isWidgetVisible(visibility, id));
}

export function hasVisibleLeft(visibility, layout = DEFAULT_LAYOUT) {
  return columnVisible(visibility, layout.left);
}

export function hasVisibleRight(visibility, layout = DEFAULT_LAYOUT) {
  return columnVisible(visibility, layout.right);
}

// Full literal class names so Tailwind can detect them.
export function gridColumnsFor(visibility, layout = DEFAULT_LAYOUT) {
  const left = hasVisibleLeft(visibility, layout);
  const right = hasVisibleRight(visibility, layout);
  if (left && right) return "xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]";
  if (right) return "xl:grid-cols-[2fr_minmax(20rem,1fr)]";
  if (left) return "xl:grid-cols-[minmax(20rem,1fr)_2fr]";
  return "xl:grid-cols-1";
}
