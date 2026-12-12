// Normalises the task's active labels (flags) for display: strings only, blanks removed, duplicates dropped.
export function activeLabels(flags) {
  const seen = new Set();
  const out = [];
  for (const f of Array.isArray(flags) ? flags : []) {
    const label = String(f ?? "").trim();
    if (!label || seen.has(label.toLowerCase())) continue;
    seen.add(label.toLowerCase());
    out.push(label);
  }
  return out;
}
