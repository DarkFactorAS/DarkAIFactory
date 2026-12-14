import test from "node:test";
import assert from "node:assert/strict";
import { collectKnownStatuses, mergeStatusOrder, moveItem } from "./statusOrder.js";

test("seeds default order when nothing stored", () => {
  assert.deepEqual(mergeStatusOrder([], ["Backlog", "InReview", "done"]), ["merge-requested", "inprogress", "selected", "backlog", "InReview", "done"]);
});

test("stored first, unknown kept, known appended", () => {
  assert.deepEqual(mergeStatusOrder(["gone", "done"], ["done", "backlog"]), ["gone", "done", "backlog"]);
});

test("collectKnownStatuses merges steps and tasks", () => {
  assert.deepEqual(collectKnownStatuses([{ key: "backlog" }], [{ statusKey: "Backlog" }, { statusKey: "x" }]), ["merge-requested", "backlog", "x"]);
});

test("moveItem", () => {
  assert.deepEqual(moveItem(["a", "b", "c"], 1, -1), ["b", "a", "c"]);
  assert.deepEqual(moveItem(["a", "b"], 0, -1), ["a", "b"]);
});
