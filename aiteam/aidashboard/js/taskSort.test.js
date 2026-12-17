import { test } from "vitest";
import assert from "node:assert/strict";
import { sortTasks } from "./taskSort.js";

const t = (key, statusKey, flags) => ({ key, statusKey, flags });
const keys = (list) => list.map((x) => x.key);

test("id mode: numeric order, 9 before 10", () => {
  assert.deepEqual(keys(sortTasks([t("DFAI-10"), t("DFAI-9"), t("DFAI-100")], "id")), ["DFAI-9", "DFAI-10", "DFAI-100"]);
});

test("id mode: project keys alphabetical", () => {
  assert.deepEqual(keys(sortTasks([t("ZED-1"), t("DFAI-10"), t("ABC-20"), t("DFAI-2")], "id")), ["ABC-20", "DFAI-2", "DFAI-10", "ZED-1"]);
});

test("status mode: full rank order", () => {
  const items = [t("A-1", "Done"), t("A-2", "Backlog"), t("A-3", "Selected"), t("A-4", "InProgress"), t("A-5", "InReview", ["aiagent-merge-requested"])];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-1", "A-5", "A-4", "A-3", "A-2"]);
});

test("status mode: default order, unknown last", () => {
  const items = [t("A-1", "Weird"), t("A-2", "Backlog"), t("A-3", "ToDo"), t("A-4", "Selected"), t("A-5", "InProgress"), t("A-6", "CodeReview"), t("A-7", "InReview"), t("A-8", "X", ["aiagent-merge-requested"]), t("A-9", "Done")];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-9", "A-8", "A-7", "A-6", "A-5", "A-4", "A-3", "A-2", "A-1"]);
});

test("status mode: merge flag beats statusKey", () => {
  const items = [t("A-1", "InProgress"), t("A-2", "Backlog", ["Aiagent-Merge-Requested"]), t("A-3", "Done", ["aiagent-merge-requested"])];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-2", "A-3", "A-1"]);
});

test("status mode: unknown statuses last, ordered by ID", () => {
  const items = [t("A-12", "InReview"), t("A-3", "Weird"), t("A-2", "Backlog"), t("A-11", "Done")];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-11", "A-12", "A-2", "A-3"]);
});

test("status mode: ties broken by ID", () => {
  const items = [t("B-1", "InProgress"), t("A-10", "InProgress"), t("A-9", "in_progress")];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-9", "A-10", "B-1"]);
});

test("status mode: missing or odd statusKey ranks last", () => {
  const items = [{ key: "A-5" }, t("A-4", null), t("A-3", 42), t("A-2", {}), t("A-1", "Backlog")];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-1", "A-2", "A-3", "A-4", "A-5"]);
});

test("does not mutate input and returns a new array", () => {
  const items = [t("A-2", "Backlog"), t("A-1", "InProgress")];
  const copy = items.slice();
  for (const mode of ["id", "status"]) {
    const out = sortTasks(items, mode);
    assert.notEqual(out, items);
    assert.deepEqual(items, copy);
  }
});

test("invalid or missing mode falls back to id", () => {
  const items = [t("A-10", "InProgress"), t("A-9", "Done")];
  for (const mode of ["bogus", undefined, null, 5]) assert.deepEqual(keys(sortTasks(items, mode)), ["A-9", "A-10"]);
});

test("status order: custom order", () => {
  const items = [t("A-1", "Backlog"), t("A-2", "Done"), t("A-3", "InProgress")];
  assert.deepEqual(keys(sortTasks(items, "status", undefined, ["done", "backlog", "inprogress"])), ["A-2", "A-1", "A-3"]);
});

test("status order: merge-requested moved later (key constant and label both work)", () => {
  const items = [t("A-1", "Backlog", ["aiagent-merge-requested"]), t("A-2", "InProgress"), t("A-3", "Done")];
  assert.deepEqual(keys(sortTasks(items, "status", undefined, ["inprogress", "merge-requested", "backlog"])), ["A-2", "A-1", "A-3"]);
  assert.deepEqual(keys(sortTasks(items, "status", undefined, ["inprogress", "aiagent-merge-requested", "backlog"])), ["A-2", "A-1", "A-3"]);
});

test("status order: merge-requested absent from list ranks by status key", () => {
  const items = [t("A-1", "Backlog"), t("A-2", "InProgress", ["aiagent-merge-requested"])];
  assert.deepEqual(keys(sortTasks(items, "status", undefined, ["backlog", "inprogress"])), ["A-1", "A-2"]);
});

test("status order: case-insensitive match", () => {
  const items = [t("A-1", "InProgress"), t("A-2", "BACKLOG")];
  assert.deepEqual(keys(sortTasks(items, "status", undefined, [" Backlog ", "INPROGRESS", ""])), ["A-2", "A-1"]);
});

test("status order: unknown statuses last, sorted by id", () => {
  const items = [t("A-9", "Weird"), t("A-2", "Other"), t("A-5", "Done")];
  assert.deepEqual(keys(sortTasks(items, "status", undefined, ["done"])), ["A-5", "A-2", "A-9"]);
});

test("status order: empty or undefined list uses default order", () => {
  const items = [t("A-1", "Done"), t("A-2", "Backlog"), t("A-3", "Selected"), t("A-4", "InProgress"), t("A-5", "X", ["aiagent-merge-requested"])];
  const expected = ["A-1", "A-5", "A-4", "A-3", "A-2"];
  for (const o of [[], undefined, null, ["", "  "]]) assert.deepEqual(keys(sortTasks(items, "status", undefined, o)), expected);
});

test("status order: id mode unaffected", () => {
  const items = [t("A-10", "Done"), t("A-9", "Backlog")];
  assert.deepEqual(keys(sortTasks(items, "id", undefined, ["done", "backlog"])), ["A-9", "A-10"]);
});
