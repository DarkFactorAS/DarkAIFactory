import { test } from "vitest";
import assert from "node:assert/strict";
import { maxPercent, isUsageExpanded, USAGE_EXPAND_PERCENT } from "./usageExpand.js";

const prov = (...ps) => [{ provider: "X", meters: ps.map((percent) => ({ percent })) }];

test("maxPercent finds highest non-null percent", () => {
  assert.equal(maxPercent([]), null);
  assert.equal(maxPercent(prov(null, null)), null);
  assert.equal(maxPercent([...prov(10, null), ...prov(42)]), 42);
});

test("isUsageExpanded uses threshold when not toggled", () => {
  assert.equal(USAGE_EXPAND_PERCENT, 80);
  assert.equal(isUsageExpanded([], null), false);
  assert.equal(isUsageExpanded(prov(79), null), false);
  assert.equal(isUsageExpanded(prov(80), null), true);
});

test("user choice wins", () => {
  assert.equal(isUsageExpanded(prov(95), false), false);
  assert.equal(isUsageExpanded(prov(1), true), true);
});

test("no data or non-array input is collapsed", () => {
  assert.equal(isUsageExpanded(undefined, null), false);
  assert.equal(isUsageExpanded(null, null), false);
  assert.equal(isUsageExpanded([{ provider: "X" }], null), false);
});

test("all meters below threshold collapse, including 79.9", () => {
  assert.equal(isUsageExpanded(prov(10, 50, 79.9), null), false);
});

test("any meter on any provider at or above 80 expands", () => {
  assert.equal(isUsageExpanded([...prov(10), ...prov(5, 80.1)], null), true);
  assert.equal(isUsageExpanded(prov(100), null), true);
});

test("null percents are ignored", () => {
  assert.equal(isUsageExpanded(prov(null, 20, null), null), false);
  assert.equal(isUsageExpanded(prov(null, 90), null), true);
});

test("user choice overrides the auto rule in both directions", () => {
  assert.equal(isUsageExpanded(prov(10), true), true);
  assert.equal(isUsageExpanded(prov(95), false), false);
  assert.equal(isUsageExpanded([], true), true);
});

test("a later update crossing 80 with no user choice expands", () => {
  assert.equal(isUsageExpanded(prov(70), null), false);
  assert.equal(isUsageExpanded(prov(85), null), true);
  assert.equal(isUsageExpanded(prov(85), false), false);
});
