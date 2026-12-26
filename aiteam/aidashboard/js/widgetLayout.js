export const WIDGET_LAYOUT_STORAGE_KEY = "aidashboard.widgetLayout";

// "backlog" covers both the Backlog and Templates sections.
export const WIDGETS = [
  { id: "filters", label: "Filters", defaultColumn: "left" },
  { id: "agents", label: "Agents", defaultColumn: "left" },
  { id: "backlog", label: "Backlog", defaultColumn: "left" },
  { id: "jira", label: "Jira issues", defaultColumn: "left" },
  { id: "orbs", label: "Model orbs", defaultColumn: "left" },
  { id: "usage", label: "AI usage", defaultColumn: "right" },
  { id: "completed", label: "Completed tasks", defaultColumn: "right" },
  { id: "projectLinks", label: "Project websites", defaultColumn: "right" },
];

export const DEFAULT_LAYOUT = {
  left: ["filters", "agents", "backlog", "jira", "orbs"],
  right: ["usage", "completed", "projectLinks"],
};

export function defaultLayout() {
  return { left: [...DEFAULT_LAYOUT.left], right: [...DEFAULT_LAYOUT.right] };
}

const KNOWN_IDS = new Set(WIDGETS.map((w) => w.id));

// Always returns a valid layout: unknown ids and duplicates dropped, missing ids appended to their default column.
export function normalizeLayout(raw) {
  if (raw === null || typeof raw !== "object" || Array.isArray(raw)) return defaultLayout();
  const seen = new Set();
  const result = { left: [], right: [] };
  for (const column of ["left", "right"]) {
    const list = Array.isArray(raw[column]) ? raw[column] : [];
    for (const id of list) {
      if (typeof id !== "string" || !KNOWN_IDS.has(id) || seen.has(id)) continue;
      seen.add(id);
      result[column].push(id);
    }
  }
  for (const { id, defaultColumn } of WIDGETS) {
    if (!seen.has(id)) result[defaultColumn].push(id);
  }
  return result;
}

export function loadLayout() {
  try {
    const raw = window.localStorage.getItem(WIDGET_LAYOUT_STORAGE_KEY);
    if (raw === null) return defaultLayout();
    return normalizeLayout(JSON.parse(raw));
  } catch {
    return defaultLayout();
  }
}

export function saveLayout(layout) {
  try {
    window.localStorage.setItem(WIDGET_LAYOUT_STORAGE_KEY, JSON.stringify(normalizeLayout(layout)));
  } catch {
    // Storage may be blocked; the layout then only lasts for this page view.
  }
}

// Only removes the layout key; view settings and collapsed-panel keys are left alone.
export function resetLayout() {
  try {
    window.localStorage.removeItem(WIDGET_LAYOUT_STORAGE_KEY);
  } catch {
    // ignore
  }
  return defaultLayout();
}

// Pure drag-end helper. overId may be a widget id, a column container id ("left"/"right") or null.
export function moveWidget(layout, activeId, overId, overColumn) {
  const current = normalizeLayout(layout);
  const from = ["left", "right"].find((c) => current[c].includes(activeId));
  if (!from || (overColumn !== "left" && overColumn !== "right")) return current;
  const next = { left: [...current.left], right: [...current.right] };
  const overIndex = overId === null || overId === undefined || overId === activeId ? -1 : next[overColumn].indexOf(overId);
  if (from === overColumn) {
    const fromIndex = next[from].indexOf(activeId);
    if (overId === activeId) return next;
    const toIndex = overIndex === -1 ? next[from].length - 1 : overIndex;
    next[from].splice(fromIndex, 1);
    next[from].splice(toIndex, 0, activeId);
    return normalizeLayout(next);
  }
  next[from].splice(next[from].indexOf(activeId), 1);
  if (overIndex === -1) next[overColumn].push(activeId);
  else next[overColumn].splice(overIndex, 0, activeId);
  return normalizeLayout(next);
}
