import test from "node:test";
import assert from "node:assert/strict";
import { shouldShowAgent } from "./autoHideAgents.js";

const helpers = {
  isWorking: (a) => a.enabled && a.state === "Running",
  agentLastError: (a) => (a.enabled && a.err ? a.err : null),
};
const mk = (o) => ({ enabled: true, state: "Idle", ...o });

test("shows everything when auto-hide is off", () => {
  for (const a of [mk({}), mk({ enabled: false }), mk({ state: "Running" })]) {
    assert.equal(shouldShowAgent(a, false, 0, helpers), true);
  }
});

test("hides idle and disabled agents when on", () => {
  assert.equal(shouldShowAgent(mk({}), true, 0, helpers), false);
  assert.equal(shouldShowAgent(mk({ enabled: false, state: "Running" }), true, 0, helpers), false);
});

test("keeps running and errored agents when on", () => {
  assert.equal(shouldShowAgent(mk({ state: "Running" }), true, 0, helpers), true);
  assert.equal(shouldShowAgent(mk({ err: { message: "x" } }), true, 0, helpers), true);
});
