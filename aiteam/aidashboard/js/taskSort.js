// DFAI-401: sorting of the AI task list. Modes: "id" (default) and "status".
import { normalizeStatusKey, isMergeRequested } from "./subtaskStatusColor.js";

// Real workflow key of "Selected for Development" (TaskTrackerPatcher seed step "Selected"), normalized.
export const SELECTED_FOR_DEVELOPMENT_KEY = "selected";

function parseKey(key) {
  const m = /^(.*?)-?(\d+)$/.exec(String(key ?? "").trim());
  return m ? { project: m[1].toLowerCase(), num: Number(m[2]) } : { project: String(key ?? "").toLowerCase(), num: Infinity };
}

function compareIds(a, b) {
  const x = parseKey(a?.key);
  const y = parseKey(b?.key);
  if (x.project !== y.project) return x.project < y.project ? -1 : 1;
  if (x.num === y.num) return 0;
  return x.num < y.num ? -1 : 1;
}

// Order-list entry that stands for merge-requested items, independent of the label value.
export const MERGE_REQUESTED_ORDER_KEY = "merge-requested";

// Default order, top to bottom; keys are the seeded workflow step keys (TaskTrackerPatcher), normalized:
// Done, Merge requested, In Review, Code Review, In Progress, Selected for Development, To Do, Backlog;
// any other status sorts after these. A saved custom order overrides this default; it only applies
// when no order has been saved.
export const DEFAULT_STATUS_ORDER_KEYS = [
  "done",
  MERGE_REQUESTED_ORDER_KEY,
  "inreview",
  "codereview",
  "inprogress",
  "selected",
  "todo",
  "backlog",
];

function normalizeOrder(statusOrder) {
  const out = [];
  if (!Array.isArray(statusOrder)) return out;
  for (const entry of statusOrder) {
    const k = normalizeStatusKey(entry);
    if (k) out.push(k);
  }
  return out;
}

function configuredRank(item, order, mergeKeys) {
  let idx = -1;
  if (isMergeRequested(item, mergeKeys.label)) {
    idx = order.findIndex((k) => mergeKeys.has(k));
  }
  if (idx < 0) {
    // Configured entries are Jira status names; the flow-step key may differ from the display/Jira status.
    const candidates = [item?.status, item?.jiraStatus, item?.statusKey].map(normalizeStatusKey).filter(Boolean);
    for (const c of candidates) {
      idx = order.indexOf(c);
      if (idx >= 0) break;
    }
  }
  return idx < 0 ? order.length : idx;
}

export function sortTasks(items, mode, mergeRequestedLabel = "aiagent-merge-requested", statusOrder = []) {
  const list = Array.isArray(items) ? items.slice() : [];
  if (mode === "status") {
    const stored = normalizeOrder(statusOrder);
    const order = stored.length > 0 ? stored : normalizeOrder(DEFAULT_STATUS_ORDER_KEYS);
    const keys = new Set([normalizeStatusKey(MERGE_REQUESTED_ORDER_KEY), normalizeStatusKey(mergeRequestedLabel)]);
    keys.label = mergeRequestedLabel;
    const rank = (t) => configuredRank(t, order, keys);
    const ranks = new Map(list.map((t) => [t, rank(t)]));
    return list.sort((a, b) => ranks.get(a) - ranks.get(b) || compareIds(a, b));
  }
  return list.sort(compareIds);
}
