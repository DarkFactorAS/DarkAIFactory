import { test } from "vitest";
import assert from "node:assert/strict";
import { groupByParent } from "./groupByParent.js";

const keys = (r) => r.map((x) => `${x.task.key}:${x.depth}`);

test("child after parent", () => {
  assert.deepEqual(keys(groupByParent([{ key: "A-1" }, { key: "A-2", parentKey: "A-1" }])), ["A-1:0", "A-2:1"]);
});
test("child listed before parent moves under parent", () => {
  assert.deepEqual(
    keys(groupByParent([{ key: "A-2", parentKey: "a-1" }, { key: "A-3" }, { key: "A-1" }])),
    ["A-3:0", "A-1:0", "A-2:1"]);
});
test("orphan child stays top-level", () => {
  assert.deepEqual(keys(groupByParent([{ key: "A-2", parentKey: "A-9" }, { key: "A-3" }])), ["A-2:0", "A-3:0"]);
});
test("no parents keeps order", () => {
  assert.deepEqual(keys(groupByParent([{ key: "A-1" }, { key: "A-2" }])), ["A-1:0", "A-2:0"]);
});
test("cycle and self-parent are top-level", () => {
  assert.deepEqual(
    keys(groupByParent([{ key: "A-1", parentKey: "A-2" }, { key: "A-2", parentKey: "A-1" }, { key: "A-3", parentKey: "A-3" }])),
    ["A-1:0", "A-2:0", "A-3:0"]);
});

test("collapsed parent hides descendants (nested), expanded shows them", () => {
  const items = [{ key: "A-1" }, { key: "A-2", parentKey: "A-1" }, { key: "A-3", parentKey: "A-2" }, { key: "B-1" }];
  assert.deepEqual(keys(groupByParent(items, () => false)), ["A-1:0", "B-1:0"]);
  assert.deepEqual(keys(groupByParent(items, (k) => k === "a-1")), ["A-1:0", "A-2:1", "B-1:0"]);
  assert.deepEqual(keys(groupByParent(items, () => true)), ["A-1:0", "A-2:1", "A-3:2", "B-1:0"]);
});
