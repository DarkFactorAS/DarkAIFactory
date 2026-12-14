// DFAI-459: pure helpers of the status order editor.
import { MERGE_REQUESTED_ORDER_KEY } from "./taskSort.js";
import { normalizeStatusKey } from "./subtaskStatusColor.js";

// Order used by taskSort.js when nothing is stored.
export const DEFAULT_STATUS_ORDER = [MERGE_REQUESTED_ORDER_KEY, "inprogress", "selected", "backlog"];

export function statusOrderLabel(key) {
  return key === MERGE_REQUESTED_ORDER_KEY ? "Merge requested" : key;
}

// Known statuses: workflow step keys, the merge-requested entry and the statusKey of the given tasks (deduplicated).
export function collectKnownStatuses(steps, tasks) {
  const out = [MERGE_REQUESTED_ORDER_KEY];
  for (const s of Array.isArray(steps) ? steps : []) out.push(s?.key);
  for (const t of Array.isArray(tasks) ? tasks : []) out.push(t?.statusKey);
  return dedupe(out);
}

function dedupe(list) {
  const seen = new Set();
  const out = [];
  for (const raw of list) {
    const key = typeof raw === "string" ? raw.trim() : "";
    const norm = normalizeStatusKey(key);
    if (!norm || seen.has(norm)) continue;
    seen.add(norm);
    out.push(key);
  }
  return out;
}

// Stored order first (unknown entries kept), then known statuses not yet in it.
// With nothing stored the default order seeds the list, then the remaining known statuses.
export function mergeStatusOrder(stored, known) {
  const base = Array.isArray(stored) && stored.length > 0 ? stored : DEFAULT_STATUS_ORDER;
  return dedupe([...base, ...(Array.isArray(known) ? known : [])]);
}

// Returns a new list with the item at index moved by delta (-1 up, +1 down); unchanged when out of range.
export function moveItem(list, index, delta) {
  const to = index + delta;
  if (index < 0 || index >= list.length || to < 0 || to >= list.length) return list;
  const next = list.slice();
  [next[index], next[to]] = [next[to], next[index]];
  return next;
}
