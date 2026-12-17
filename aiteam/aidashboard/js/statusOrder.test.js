import { test } from "vitest";
import assert from "node:assert/strict";
import { collectKnownStatuses, mergeStatusOrder, reorderItem, DEFAULT_STATUS_ORDER } from "./statusOrder.js";

test("seeds default order when nothing stored", () => {
  assert.deepEqual(mergeStatusOrder([], ["Backlog", "InReview", "done"]), ["done", "merge-requested", "inreview", "codereview", "inprogress", "selected", "todo", "backlog"]);
});

test("stored first, unknown kept, known appended", () => {
  assert.deepEqual(mergeStatusOrder(["gone", "done"], ["done", "backlog"]), ["gone", "done", "backlog"]);
});

test("collectKnownStatuses merges steps and tasks", () => {
  assert.deepEqual(collectKnownStatuses([{ key: "backlog" }], [{ statusKey: "Backlog" }, { statusKey: "x" }]), ["merge-requested", "backlog", "x"]);
});

test("mergeStatusOrder with nothing stored yields the default order first", () => {
  assert.deepEqual(mergeStatusOrder(undefined, ["x"]).slice(0, 8), DEFAULT_STATUS_ORDER);
  assert.equal(mergeStatusOrder([], []).length, 8);
});

test("reorderItem moves down", () => {
  assert.deepEqual(reorderItem(["a", "b", "c", "d"], 0, 2), ["b", "c", "a", "d"]);
});

test("reorderItem moves up", () => {
  assert.deepEqual(reorderItem(["a", "b", "c", "d"], 3, 1), ["a", "d", "b", "c"]);
});

test("reorderItem returns the original list when from === to or out of range", () => {
  const list = ["a", "b", "c"];
  assert.equal(reorderItem(list, 1, 1), list);
  assert.equal(reorderItem(list, -1, 1), list);
  assert.equal(reorderItem(list, 3, 0), list);
  assert.equal(reorderItem(list, 0, 3), list);
  assert.equal(reorderItem(list, 0, -1), list);
});

test("reorderItem does not mutate the input", () => {
  const list = ["a", "b", "c"];
  const out = reorderItem(list, 0, 2);
  assert.notEqual(out, list);
  assert.deepEqual(list, ["a", "b", "c"]);
});
