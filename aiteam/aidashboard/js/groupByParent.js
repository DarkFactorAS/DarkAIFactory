// DFAI-334: orders tasks so that a subtask is listed directly under its parent (when both are in the list).
// Returns a flat list of { task, depth }. A task whose parent is not in the list (or that is part of a
// parent cycle / self-parented) stays top-level with depth 0.
// DFAI-344/354: optional isExpanded(lowercaseParentKey) - when it returns false, the descendants of that task are omitted.
export function groupByParent(items, isExpanded) {
  const list = items ?? [];
  const keyOf = (t) => String(t.key).toLowerCase();
  const byKey = new Map();
  for (const t of list) if (!byKey.has(keyOf(t))) byKey.set(keyOf(t), t);

  // Resolve the parent of each task; ignore it when missing, self-referencing or cyclic.
  const parentOf = new Map();
  for (const t of list) {
    const p = t.parentKey ? String(t.parentKey).toLowerCase() : null;
    if (!p || p === keyOf(t) || !byKey.has(p)) continue;
    const seen = new Set([keyOf(t)]);
    let cur = p;
    let cyclic = false;
    while (cur) {
      if (seen.has(cur)) { cyclic = true; break; }
      seen.add(cur);
      const next = byKey.get(cur)?.parentKey;
      cur = next && byKey.has(String(next).toLowerCase()) ? String(next).toLowerCase() : null;
    }
    if (!cyclic) parentOf.set(keyOf(t), p);
  }

  const children = new Map();
  for (const t of list) {
    const p = parentOf.get(keyOf(t));
    if (!p) continue;
    if (!children.has(p)) children.set(p, []);
    children.get(p).push(t);
  }

  const result = [];
  const hidden = new Set();
  const emit = (t, depth) => {
    result.push({ task: t, depth });
    const kids = children.get(keyOf(t)) ?? [];
    if (isExpanded && !isExpanded(keyOf(t))) { hidden.add(t); return skip(kids); }
    for (const c of kids) emit(c, depth + 1);
  };
  const skip = (kids) => { for (const c of kids) { hidden.add(c); skip(children.get(keyOf(c)) ?? []); } };
  for (const t of list) if (!parentOf.has(keyOf(t))) emit(t, 0);
  // Cyclic tasks are top-level by definition: emit any not yet listed.
  const listed = new Set(result.map((r) => r.task));
  for (const t of list) if (!listed.has(t) && !hidden.has(t)) result.push({ task: t, depth: 0 });
  return result;
}

// DFAI-402: returns the Set of lowercase task keys that have at least one descendant in workingKeys.
// Walks the whole ancestor chain of every working task (so grandparents are marked too). A working task
// is only included when it also has a working descendant. Missing parents and cycles are handled safely.
export function ancestorsOfWorking(items, workingKeys) {
  const list = items ?? [];
  const lower = (k) => String(k).toLowerCase();
  const working = new Set([...(workingKeys ?? [])].map(lower));
  const parentOf = new Map();
  for (const t of list) {
    if (t?.key == null || !t.parentKey) continue;
    const k = lower(t.key);
    if (!parentOf.has(k)) parentOf.set(k, lower(t.parentKey));
  }
  const result = new Set();
  for (const w of working) {
    const seen = new Set([w]);
    let cur = parentOf.get(w);
    while (cur && !seen.has(cur)) {
      seen.add(cur);
      result.add(cur);
      cur = parentOf.get(cur);
    }
  }
  // A task in a cycle that reaches itself via a working descendant is still its own ancestor-less root; drop self-only marks.
  for (const w of working) {
    if (result.has(w) && !hasWorkingDescendant(w, parentOf, working)) result.delete(w);
  }
  return result;
}

function hasWorkingDescendant(key, parentOf, working) {
  for (const w of working) {
    if (w === key) continue;
    const seen = new Set([w]);
    let cur = parentOf.get(w);
    while (cur && !seen.has(cur)) {
      if (cur === key) return true;
      seen.add(cur);
      cur = parentOf.get(cur);
    }
  }
  return false;
}

// Returns the de-duplicated, sorted capabilities (raw casing kept) of the task itself plus all its descendants
// (any depth). capsByKey is the Map from workingCapabilitiesByKey (lowercase issue key -> capabilities).
// Uses the same parent map and key normalisation as ancestorsOfWorking; cycles are guarded with a visited set.
export function descendantCapabilities(items, capsByKey, taskKey) {
  if (taskKey == null || !capsByKey) return [];
  const lower = (k) => String(k).toLowerCase();
  const childrenOf = new Map();
  const seenKeys = new Set();
  for (const t of items ?? []) {
    if (t?.key == null) continue;
    const k = lower(t.key);
    if (seenKeys.has(k)) continue; // first occurrence wins, as in ancestorsOfWorking
    seenKeys.add(k);
    if (!t.parentKey) continue;
    const p = lower(t.parentKey);
    if (!childrenOf.has(p)) childrenOf.set(p, []);
    childrenOf.get(p).push(k);
  }
  const root = lower(taskKey);
  const visited = new Set([root]);
  const stack = [root];
  const caps = new Set();
  while (stack.length) {
    const cur = stack.pop();
    for (const c of capsByKey.get(cur) ?? []) caps.add(c);
    for (const child of childrenOf.get(cur) ?? []) {
      if (visited.has(child)) continue;
      visited.add(child);
      stack.push(child);
    }
  }
  return [...caps].sort();
}
