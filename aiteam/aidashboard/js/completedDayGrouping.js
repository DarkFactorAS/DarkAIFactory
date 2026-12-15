const num = (v) => (typeof v === "number" && Number.isFinite(v) ? v : null);
const str = (v) => (typeof v === "string" ? v : "");

function normaliseSubtask(s) {
  return { key: str(s?.key), title: str(s?.title), costUsd: num(s?.costUsd), aiDurationMs: num(s?.aiDurationMs) };
}

// Sums reported values; null when none reported (shown as N/A rather than 0).
function sumReported(values) {
  const reported = values.filter((v) => v != null);
  return reported.length ? reported.reduce((a, b) => a + b, 0) : null;
}

// Normalises the /api/tasks/completed/detail response. A master's own cost/duration is kept when reported;
// otherwise it is rolled up from its subtasks. Order of the input (newest completion first, as returned by the server) is preserved.
export function groupCompletedDay(masters) {
  if (!Array.isArray(masters)) return [];
  return masters.filter((m) => m && typeof m === "object").map((m) => {
    const subtasks = (Array.isArray(m.subtasks) ? m.subtasks : []).filter((s) => s && typeof s === "object").map(normaliseSubtask);
    return {
      key: str(m.key),
      id: m.id == null ? null : String(m.id),
      title: str(m.title),
      description: str(m.description),
      costUsd: num(m.costUsd) ?? sumReported(subtasks.map((s) => s.costUsd)),
      aiDurationMs: num(m.aiDurationMs) ?? sumReported(subtasks.map((s) => s.aiDurationMs)),
      completedAt: typeof m.completedAt === "string" && !Number.isNaN(Date.parse(m.completedAt)) ? m.completedAt : null,
      subtasks,
    };
  });
}
