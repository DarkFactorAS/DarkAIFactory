import test from "node:test";
import assert from "node:assert/strict";
import { isSubtasksOpen, subtaskPercent } from "./subtaskExpand.js";

const t = (done, total) => ({ key: "AB-1", subtaskDone: done, subtaskTotal: total });

test("0% is collapsed by default", () => assert.equal(isSubtasksOpen(t(0, 3), new Map()), false));
test("more than 0% is expanded by default", () => assert.equal(isSubtasksOpen(t(1, 3), new Map()), true));
test("rounded 0% (1 of 300) is collapsed", () => {
  assert.equal(subtaskPercent(1, 300), 0);
  assert.equal(isSubtasksOpen(t(1, 300), new Map()), false);
});
test("override wins over the default (case-insensitive key)", () => {
  assert.equal(isSubtasksOpen(t(0, 3), new Map([["ab-1", true]])), true);
  assert.equal(isSubtasksOpen(t(2, 3), new Map([["ab-1", false]])), false);
});
test("no subtasks gives 0", () => assert.equal(subtaskPercent(0, 0), 0));
