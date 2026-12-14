// DFAI-459: pure helpers of the status order editor.
import { MERGE_REQUESTED_ORDER_KEY, DEFAULT_STATUS_ORDER_KEYS } from "./taskSort.js";
import { normalizeStatusKey } from "./subtaskStatusColor.js";

// Order used by taskSort.js when nothing is stored.
export const DEFAULT_STATUS_ORDER = DEFAULT_STATUS_ORDER_KEYS;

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
// The canonical representation is the flow-step key (it matches task.statusKey used by taskSort.js).
// Entries given as a step's Jira status or display name are translated to that step key.
export function toStepKeys(order, steps) {
  const byName = new Map();
  for (const s of Array.isArray(steps) ? steps : []) {
    const key = typeof s?.key === "string" ? s.key.trim() : "";
    if (!key) continue;
    byName.set(normalizeStatusKey(key), key);
  }
  for (const s of Array.isArray(steps) ? steps : []) {
    const key = typeof s?.key === "string" ? s.key.trim() : "";
    if (!key) continue;
    for (const alias of [s.jiraStatus, s.name]) {
      const norm = normalizeStatusKey(typeof alias === "string" ? alias.trim() : "");
      if (norm && !byName.has(norm)) byName.set(norm, key);
    }
  }
  return (Array.isArray(order) ? order : []).map((e) => {
    const norm = normalizeStatusKey(typeof e === "string" ? e.trim() : "");
    return (norm && byName.get(norm)) || e;
  });
}

export function mergeStatusOrder(stored, known, steps) {
  const base = Array.isArray(stored) && stored.length > 0 ? stored : DEFAULT_STATUS_ORDER;
  return dedupe([...toStepKeys(base, steps), ...(Array.isArray(known) ? known : [])]);
}

// Returns a new list with the item at `from` moved to index `to` (splice semantics); the input is never mutated.
// Out-of-range indexes or from === to return the original list unchanged.
export function reorderItem(list, from, to) {
  if (!Array.isArray(list) || !Number.isInteger(from) || !Number.isInteger(to)) return list;
  if (from === to || from < 0 || from >= list.length || to < 0 || to >= list.length) return list;
  const next = list.slice();
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}
