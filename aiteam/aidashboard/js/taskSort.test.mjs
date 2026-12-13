import test from "node:test";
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
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-5", "A-4", "A-3", "A-2", "A-1"]);
});

test("status mode: merge flag beats statusKey", () => {
  const items = [t("A-1", "InProgress"), t("A-2", "Backlog", ["Aiagent-Merge-Requested"]), t("A-3", "Done", ["aiagent-merge-requested"])];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-2", "A-3", "A-1"]);
});

test("status mode: unknown statuses last, ordered by ID", () => {
  const items = [t("A-12", "InReview"), t("A-3", "Weird"), t("A-2", "Backlog"), t("A-11", "Done")];
  assert.deepEqual(keys(sortTasks(items, "status")), ["A-2", "A-3", "A-11", "A-12"]);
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
