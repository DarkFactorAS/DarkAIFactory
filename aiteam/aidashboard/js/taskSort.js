// DFAI-411: sorting of the AI task list. Modes: "id" (default) and "status".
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

function statusRank(item, mergeRequestedLabel) {
  if (isMergeRequested(item, mergeRequestedLabel)) return 1;
  const key = normalizeStatusKey(item?.statusKey);
  if (key === "inprogress") return 2;
  if (key === SELECTED_FOR_DEVELOPMENT_KEY) return 3;
  if (key === "backlog") return 4;
  return 5;
}

export function sortTasks(items, mode, mergeRequestedLabel = "aiagent-merge-requested") {
  const list = Array.isArray(items) ? items.slice() : [];
  if (mode === "status") {
    const ranks = new Map(list.map((t) => [t, statusRank(t, mergeRequestedLabel)]));
    return list.sort((a, b) => ranks.get(a) - ranks.get(b) || compareIds(a, b));
  }
  return list.sort(compareIds);
}
