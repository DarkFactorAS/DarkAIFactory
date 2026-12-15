import { test } from "node:test";
import assert from "node:assert/strict";
import { groupCompletedDay } from "./completedDayGrouping.js";

test("empty or invalid list gives empty array", () => {
  assert.deepEqual(groupCompletedDay([]), []);
  assert.deepEqual(groupCompletedDay(null), []);
  assert.deepEqual(groupCompletedDay(undefined), []);
});

test("keeps reported master totals and subtasks in order", () => {
  const [m] = groupCompletedDay([{ key: "A-1", id: 7, title: "T", description: "D", costUsd: 1.5, aiDurationMs: 3000,
    subtasks: [{ key: "A-2", title: "s", costUsd: 1, aiDurationMs: 2000 }, { key: "A-3", title: "u", costUsd: 0.5, aiDurationMs: 1000 }] }]);
  assert.equal(m.costUsd, 1.5);
  assert.equal(m.aiDurationMs, 3000);
  assert.equal(m.id, "7");
  assert.deepEqual(m.subtasks.map((s) => s.key), ["A-2", "A-3"]);
});

test("rolls up totals from subtasks when master has none", () => {
  const [m] = groupCompletedDay([{ key: "A-1", subtasks: [
    { key: "A-2", costUsd: 1, aiDurationMs: 2000 }, { key: "A-3", costUsd: null, aiDurationMs: 1000 }] }]);
  assert.equal(m.costUsd, 1);
  assert.equal(m.aiDurationMs, 3000);
});

test("null/missing fields normalise without throwing", () => {
  const [m] = groupCompletedDay([null, { key: "A-1", title: null, description: undefined, costUsd: "x", subtasks: [null, {}] }]);
  assert.equal(m.title, "");
  assert.equal(m.description, "");
  assert.equal(m.id, null);
  assert.equal(m.costUsd, null);
  assert.equal(m.aiDurationMs, null);
  assert.deepEqual(m.subtasks, [{ key: "", title: "", costUsd: null, aiDurationMs: null }]);
});

test("no subtasks gives empty subtasks array and null totals", () => {
  const [m] = groupCompletedDay([{ key: "A-1", title: "T" }]);
  assert.deepEqual(m.subtasks, []);
  assert.equal(m.costUsd, null);
});

test("valid completedAt is kept unchanged", () => {
  const [m] = groupCompletedDay([{ key: "A-1", completedAt: "2026-12-15T10:30:00Z" }]);
  assert.equal(m.completedAt, "2026-12-15T10:30:00Z");
});

test("missing, non-string or unparseable completedAt becomes null", () => {
  const out = groupCompletedDay([{ key: "A" }, { key: "B", completedAt: 123 }, { key: "C", completedAt: "nope" }, { key: "D", completedAt: null }]);
  assert.deepEqual(out.map((m) => m.completedAt), [null, null, null, null]);
});

test("master order matches input order", () => {
  assert.deepEqual(groupCompletedDay([{ key: "B" }, { key: "A" }, { key: "C" }]).map((m) => m.key), ["B", "A", "C"]);
});
