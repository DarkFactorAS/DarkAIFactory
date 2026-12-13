import { test } from "node:test";
import assert from "node:assert/strict";
import { bucketByLocalDay, truncateTitle } from "./completedTasksChart.js";

// Tuesday 8 Dec 2026, local noon.
const NOW = new Date(2026, 11, 8, 12, 0, 0);
const at = (y, m, d, h = 12, min = 0, s = 0) => new Date(y, m - 1, d, h, min, s).toISOString();

test("returns 7 entries oldest first with correct letters", () => {
  const result = bucketByLocalDay([], NOW);
  assert.equal(result.length, 7);
  assert.deepEqual(
    result.map((b) => b.dateKey),
    ["2026-12-02", "2026-12-03", "2026-12-04", "2026-12-05", "2026-12-06", "2026-12-07", "2026-12-08"],
  );
  // Wed Thu Fri Sat Sun Mon Tue
  assert.deepEqual(result.map((b) => b.letter), ["W", "T", "F", "S", "S", "M", "T"]);
  assert.equal(result[6].label, "Tue 8 Dec");
  assert.equal(result[6].date.getHours(), 0);
});

test("tasks just before and after local midnight land in different days", () => {
  const tasks = [
    { id: "a", completedAt: at(2026, 12, 7, 23, 59, 59) },
    { id: "b", completedAt: at(2026, 12, 8, 0, 0, 1) },
  ];
  const result = bucketByLocalDay(tasks, NOW);
  assert.deepEqual(result[5].tasks.map((t) => t.id), ["a"]);
  assert.deepEqual(result[6].tasks.map((t) => t.id), ["b"]);
});

test("empty day has zero count and sums", () => {
  const result = bucketByLocalDay([{ completedAt: at(2026, 12, 8), costUsd: 1 }], NOW);
  assert.equal(result[0].count, 0);
  assert.equal(result[0].costUsd, 0);
  assert.equal(result[0].aiDurationMs, 0);
  assert.deepEqual(result[0].tasks, []);
});

test("null and undefined cost and duration count as 0", () => {
  const tasks = [
    { completedAt: at(2026, 12, 8, 9), costUsd: null, aiDurationMs: undefined },
    { completedAt: at(2026, 12, 8, 10) },
  ];
  const today = bucketByLocalDay(tasks, NOW)[6];
  assert.equal(today.count, 2);
  assert.equal(today.costUsd, 0);
  assert.equal(today.aiDurationMs, 0);
});

test("sums across several tasks", () => {
  const tasks = [
    { completedAt: at(2026, 12, 8, 9), costUsd: 1.5, aiDurationMs: 1000 },
    { completedAt: at(2026, 12, 8, 10), costUsd: 2.25, aiDurationMs: 2000 },
    { completedAt: at(2026, 12, 8, 11), costUsd: null, aiDurationMs: 500 },
  ];
  const today = bucketByLocalDay(tasks, NOW)[6];
  assert.equal(today.count, 3);
  assert.equal(today.costUsd, 3.75);
  assert.equal(today.aiDurationMs, 3500);
});

test("tasks within a day are sorted newest first", () => {
  const tasks = [
    { id: 1, completedAt: at(2026, 12, 8, 9) },
    { id: 3, completedAt: at(2026, 12, 8, 11) },
    { id: 2, completedAt: at(2026, 12, 8, 10) },
  ];
  assert.deepEqual(bucketByLocalDay(tasks, NOW)[6].tasks.map((t) => t.id), [3, 2, 1]);
});

test("ignores unparseable and out-of-range tasks", () => {
  const tasks = [
    { completedAt: "not a date" },
    { completedAt: null },
    { completedAt: at(2026, 12, 1, 12) },
    { completedAt: at(2026, 12, 9, 12) },
  ];
  assert.equal(bucketByLocalDay(tasks, NOW).reduce((n, b) => n + b.count, 0), 0);
});

test("only the last bucket is today", () => {
  const result = bucketByLocalDay([], NOW);
  assert.deepEqual(result.map((b) => b.isToday), [false, false, false, false, false, false, true]);
});

test("truncateTitle caps at 20 characters including the ellipsis", () => {
  assert.equal(truncateTitle("Short"), "Short");
  assert.equal(truncateTitle("a".repeat(20)), "a".repeat(20));
  assert.equal(truncateTitle("a".repeat(21)), `${"a".repeat(19)}…`);
  assert.equal(truncateTitle(""), "");
  assert.equal(truncateTitle(null), "");
  assert.equal(truncateTitle(undefined), "");
});
