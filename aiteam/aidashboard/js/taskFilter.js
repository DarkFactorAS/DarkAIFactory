import { sparringState } from "./sparringState.js";

export const TASK_FILTER_STORAGE_KEY = "aidashboard.taskFilter";
export const DEFAULT_TASK_FILTER = { sparring: true, tasks: true };

// Always returns a fresh object with exactly two booleans; anything invalid falls back to all-on.
export function normalizeTaskFilter(value) {
  let v = value;
  if (typeof v === "string") {
    try {
      v = JSON.parse(v);
    } catch {
      return { ...DEFAULT_TASK_FILTER };
    }
  }
  if (v && typeof v === "object" && typeof v.sparring === "boolean" && typeof v.tasks === "boolean") {
    return { sparring: v.sparring, tasks: v.tasks };
  }
  return { ...DEFAULT_TASK_FILTER };
}

export function loadTaskFilter() {
  try {
    const raw = window.localStorage.getItem(TASK_FILTER_STORAGE_KEY);
    if (raw == null) return { ...DEFAULT_TASK_FILTER };
    return normalizeTaskFilter(JSON.parse(raw));
  } catch {
    return { ...DEFAULT_TASK_FILTER };
  }
}

export function saveTaskFilter(filter) {
  try {
    window.localStorage.setItem(TASK_FILTER_STORAGE_KEY, JSON.stringify(normalizeTaskFilter(filter)));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}

// "All" is derived from the other two and never stored.
export function isAllOn(filter) {
  const f = normalizeTaskFilter(filter);
  return f.sparring && f.tasks;
}

export function toggleFilter(filter, which) {
  const f = normalizeTaskFilter(filter);
  switch (which) {
    case "all": {
      const on = !(f.sparring && f.tasks);
      return { sparring: on, tasks: on };
    }
    case "sparring":
      return { sparring: !f.sparring, tasks: f.tasks };
    case "tasks":
      return { sparring: f.sparring, tasks: !f.tasks };
    default:
      return f;
  }
}

export function filterTasks(tasks, filter) {
  const list = Array.isArray(tasks) ? tasks : [];
  const f = normalizeTaskFilter(filter);
  if (f.sparring && f.tasks) return [...list];
  if (!f.sparring && !f.tasks) return [];
  return list.filter(
    (t) =>
      (f.sparring && sparringState(t?.flags) !== null) || (f.tasks && t?.statusKey !== "Backlog"),
  );
}
