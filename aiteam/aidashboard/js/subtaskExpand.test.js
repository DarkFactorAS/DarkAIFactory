import { test } from "vitest";
import assert from "node:assert/strict";
import { isSubtasksOpen, subtaskPercent } from "./subtaskExpand.js";

const t = (pct) => ({ key: "AB-1", subtaskPercent: pct });

test("0% is collapsed by default", () => assert.equal(isSubtasksOpen(t(0), new Map()), false));
test("more than 0% is expanded by default", () => assert.equal(isSubtasksOpen(t(25), new Map()), true));
test("missing subtaskPercent is treated as 0 and collapsed", () => {
  assert.equal(subtaskPercent({ key: "AB-1" }), 0);
  assert.equal(subtaskPercent(undefined), 0);
  assert.equal(isSubtasksOpen({ key: "AB-1" }, new Map()), false);
});
test("percent comes from subtaskPercent, not done/total", () => {
  assert.equal(subtaskPercent({ subtaskDone: 3, subtaskTotal: 3, subtaskPercent: 88 }), 88);
  assert.equal(isSubtasksOpen({ key: "AB-1", subtaskDone: 0, subtaskTotal: 3, subtaskPercent: 25 }, new Map()), true);
});
test("override wins over the default (case-insensitive key)", () => {
  assert.equal(isSubtasksOpen(t(0), new Map([["ab-1", true]])), true);
  assert.equal(isSubtasksOpen(t(88), new Map([["ab-1", false]])), false);
});
