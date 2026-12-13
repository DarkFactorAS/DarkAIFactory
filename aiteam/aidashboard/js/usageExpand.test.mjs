import test from "node:test";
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
