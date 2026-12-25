import { test } from "vitest";
import assert from "node:assert/strict";
import { bucketByLocalDay, bucketByIsoWeek, bucketByLocalMonth, bucketRange, truncateTitle } from "./completedTasksChart.js";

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

// ---- bucketByIsoWeek ----

test("week: 7 buckets oldest first, Monday keys, letters and labels", () => {
  const result = bucketByIsoWeek([], NOW); // NOW = Tue 8 Dec 2026 (ISO week 50)
  assert.equal(result.length, 7);
  assert.deepEqual(
    result.map((b) => b.dateKey),
    ["2026-10-26", "2026-11-02", "2026-11-09", "2026-11-16", "2026-11-23", "2026-11-30", "2026-12-07"],
  );
  assert.equal(result[6].dateKey, "2026-12-07");
  assert.equal(result[0].dateKey, "2026-10-26");
  assert.deepEqual(result.map((b) => b.letter), ["44", "45", "46", "47", "48", "49", "50"]);
  assert.equal(result[6].label, "Week 50, 2026");
  assert.equal(result[6].date.getDay(), 1);
  assert.equal(result[6].date.getHours(), 0);
});

test("week: Sunday 23:59 goes to previous week, Monday 00:00 to current", () => {
  const tasks = [
    { id: "a", completedAt: at(2026, 12, 6, 23, 59, 59) },
    { id: "b", completedAt: at(2026, 12, 7, 0, 0, 0) },
  ];
  const result = bucketByIsoWeek(tasks, NOW);
  assert.deepEqual(result[5].tasks.map((t) => t.id), ["a"]);
  assert.deepEqual(result[6].tasks.map((t) => t.id), ["b"]);
});

test("week: year change gives 53-week year then week 1 with ISO week-year label", () => {
  const now = new Date(2027, 0, 6, 12); // Wed 6 Jan 2027, ISO week 1 of 2027
  const result = bucketByIsoWeek([], now);
  assert.deepEqual(result.map((b) => b.letter), ["48", "49", "50", "51", "52", "53", "1"]);
  assert.equal(result[5].label, "Week 53, 2026");
  assert.equal(result[6].label, "Week 1, 2027");
});

test("week: 29 Dec 2025 is Week 1, 2026", () => {
  const result = bucketByIsoWeek([], new Date(2026, 0, 2, 12));
  assert.equal(result[6].dateKey, "2025-12-29");
  assert.equal(result[6].letter, "1");
  assert.equal(result[6].label, "Week 1, 2026");
  assert.equal(result[5].label, "Week 52, 2025");
});

test("week: boundaries stay at local Monday midnight across a DST change", () => {
  // Late Oct / late Mar DST changes in many zones; check whichever zone the runner uses.
  for (const now of [new Date(2026, 10, 4, 12), new Date(2026, 2, 31, 12), new Date(2026, 3, 1, 12)]) {
    const result = bucketByIsoWeek([], now);
    for (const b of result) {
      assert.equal(b.date.getDay(), 1);
      assert.equal(b.date.getHours(), 0);
      assert.equal(b.date.getMinutes(), 0);
    }
  }
  // Task just after the switch week boundary lands in the right week.
  const now = new Date(2026, 10, 4, 12);
  const tasks = [
    { id: "a", completedAt: at(2026, 10, 26, 0, 0, 0) },
    { id: "b", completedAt: at(2026, 10, 25, 23, 59, 59) },
  ];
  const result = bucketByIsoWeek(tasks, now);
  const idxA = result.findIndex((b) => b.dateKey === "2026-10-26");
  assert.deepEqual(result[idxA].tasks.map((t) => t.id), ["a"]);
  assert.deepEqual(result[idxA - 1].tasks.map((t) => t.id), ["b"]);
});

test("week: empty, dropped, sums, sorting and isToday", () => {
  assert.ok(bucketByIsoWeek([], NOW).every((b) => b.count === 0));
  const tasks = [
    { id: 1, completedAt: at(2026, 12, 8, 9), costUsd: 1.5, aiDurationMs: 1000 },
    { id: 3, completedAt: at(2026, 12, 8, 11), costUsd: NaN, aiDurationMs: 500 },
    { id: 2, completedAt: at(2026, 12, 7, 10), costUsd: 2, aiDurationMs: null },
    { completedAt: at(2026, 10, 25, 12) }, // older than first bucket
    { completedAt: at(2026, 12, 14, 12) }, // future
    { completedAt: "nope" },
    { completedAt: null },
  ];
  const result = bucketByIsoWeek(tasks, NOW);
  assert.equal(result.reduce((n, b) => n + b.count, 0), 3);
  assert.deepEqual(result[6].tasks.map((t) => t.id), [3, 1, 2]);
  assert.equal(result[6].costUsd, 3.5);
  assert.equal(result[6].aiDurationMs, 1500);
  assert.deepEqual(result.map((b) => b.isToday), [false, false, false, false, false, false, true]);
});

// ---- bucketByLocalMonth ----

test("month: letters, keys and labels for December 2026", () => {
  const result = bucketByLocalMonth([], NOW);
  assert.equal(result.length, 7);
  assert.deepEqual(result.map((b) => b.letter), ["J", "J", "A", "S", "O", "N", "D"]);
  assert.deepEqual(
    result.map((b) => b.dateKey),
    ["2026-06", "2026-07", "2026-08", "2026-09", "2026-10", "2026-11", "2026-12"],
  );
  assert.deepEqual(
    result.map((b) => b.label),
    ["June 2026", "July 2026", "August 2026", "September 2026", "October 2026", "November 2026", "December 2026"],
  );
  assert.equal(result[6].date.getDate(), 1);
});

test("month: year change", () => {
  const result = bucketByLocalMonth([], new Date(2027, 1, 10, 12));
  assert.deepEqual(result.map((b) => b.dateKey), ["2026-08", "2026-09", "2026-10", "2026-11", "2026-12", "2027-01", "2027-02"]);
  assert.equal(result[5].label, "January 2027");
});

test("month: last day 23:59 vs 1st 00:00", () => {
  const tasks = [
    { id: "a", completedAt: at(2026, 11, 30, 23, 59, 59) },
    { id: "b", completedAt: at(2026, 12, 1, 0, 0, 0) },
  ];
  const result = bucketByLocalMonth(tasks, NOW);
  assert.deepEqual(result[5].tasks.map((t) => t.id), ["a"]);
  assert.deepEqual(result[6].tasks.map((t) => t.id), ["b"]);
});

test("month: empty, dropped, sums, sorting and isToday", () => {
  assert.ok(bucketByLocalMonth([], NOW).every((b) => b.count === 0));
  const tasks = [
    { id: 1, completedAt: at(2026, 12, 2), costUsd: 1, aiDurationMs: 10 },
    { id: 2, completedAt: at(2026, 12, 20), costUsd: 2, aiDurationMs: 20 },
    { completedAt: at(2026, 5, 31, 12) }, // older than first bucket
    { completedAt: at(2027, 1, 1, 0) }, // future
    { completedAt: "bad" },
    {},
  ];
  const result = bucketByLocalMonth(tasks, NOW);
  assert.equal(result.reduce((n, b) => n + b.count, 0), 2);
  assert.deepEqual(result[6].tasks.map((t) => t.id), [2, 1]);
  assert.equal(result[6].costUsd, 3);
  assert.equal(result[6].aiDurationMs, 30);
  assert.deepEqual(result.map((b) => b.isToday), [false, false, false, false, false, false, true]);
});

const iso = (y, m, d) => new Date(y, m, d).toISOString();
const bk = (y, m, d) => ({ date: new Date(y, m, d) });
const sameLocal = (isoStr, y, m, d) => {
  const x = new Date(isoStr);
  return x.getFullYear() === y && x.getMonth() === m && x.getDate() === d && x.getHours() === 0 && x.getMinutes() === 0;
};

test("bucketRange covers a day", () => {
  assert.deepEqual(bucketRange("days", bk(2026, 11, 8)), { from: iso(2026, 11, 8), to: iso(2026, 11, 9) });
});

test("bucketRange covers a week", () => {
  assert.deepEqual(bucketRange("weeks", bk(2026, 11, 7)), { from: iso(2026, 11, 7), to: iso(2026, 11, 14) });
});

test("bucketRange covers a month", () => {
  assert.deepEqual(bucketRange("months", bk(2026, 10, 1)), { from: iso(2026, 10, 1), to: iso(2026, 11, 1) });
});

test("bucketRange rolls December over to January", () => {
  const r = bucketRange("months", bk(2026, 11, 1));
  assert.ok(sameLocal(r.from, 2026, 11, 1));
  assert.ok(sameLocal(r.to, 2027, 0, 1));
  assert.ok(sameLocal(bucketRange("days", bk(2026, 11, 31)).to, 2027, 0, 1));
  assert.ok(sameLocal(bucketRange("weeks", bk(2026, 11, 28)).to, 2027, 0, 4));
});

test("bucketRange uses local dates across daylight-saving transitions", () => {
  // Mid-March / late-October / early-November days include the usual DST changes; local midnights must hold.
  for (const [y, m, d] of [[2026, 2, 8], [2026, 2, 29], [2026, 9, 25], [2026, 10, 1]]) {
    const r = bucketRange("days", bk(y, m, d));
    assert.ok(sameLocal(r.from, y, m, d));
    const next = new Date(y, m, d + 1);
    assert.ok(sameLocal(r.to, next.getFullYear(), next.getMonth(), next.getDate()));
  }
});
