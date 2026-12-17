import { test } from "vitest";
import assert from "node:assert/strict";
import { METRIC_RANGES, enabledCapabilities, pageStatusText } from "./agentsPage.js";

test("enabledCapabilities keeps only enabled ones in canonical order", () => {
  const agent = {
    capabilities: [
      { capability: "Review", enabled: true },
      { capability: "Builder", enabled: true },
      { capability: "Jira", enabled: false },
    ],
  };
  assert.deepEqual(enabledCapabilities(agent), ["Builder", "Review"]);
  assert.deepEqual(enabledCapabilities(null), []);
});

test("pageStatusText falls back to Idle", () => {
  assert.equal(pageStatusText(null), "Idle");
  assert.equal(pageStatusText("Offline"), "Offline");
});

test("both metric ranges are shown", () => {
  assert.deepEqual(METRIC_RANGES.map(([k]) => k), ["allTime", "last7Days"]);
});
