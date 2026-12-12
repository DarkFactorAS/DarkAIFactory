// DFAI-334: orders tasks so that a subtask is listed directly under its parent (when both are in the list).
// Returns a flat list of { task, depth }. A task whose parent is not in the list (or that is part of a
// parent cycle / self-parented) stays top-level with depth 0.
export function groupByParent(items) {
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
  const emit = (t, depth) => {
    result.push({ task: t, depth });
    for (const c of children.get(keyOf(t)) ?? []) emit(c, depth + 1);
  };
  for (const t of list) if (!parentOf.has(keyOf(t))) emit(t, 0);
  // Cyclic tasks are top-level by definition: emit any not yet listed.
  const listed = new Set(result.map((r) => r.task));
  for (const t of list) if (!listed.has(t)) result.push({ task: t, depth: 0 });
  return result;
}
