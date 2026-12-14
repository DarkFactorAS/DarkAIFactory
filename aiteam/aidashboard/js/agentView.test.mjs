import test from "node:test";
import assert from "node:assert/strict";
import {
  AGENT_VIEWS,
  AGENT_VIEW_STORAGE_KEY,
  agentViewFields,
  normalizeAgentView,
  readStoredAgentView,
  storeAgentView,
} from "./agentView.js";

function withStorage(initial, fn) {
  const data = new Map(Object.entries(initial));
  globalThis.window = {
    localStorage: { getItem: (k) => (data.has(k) ? data.get(k) : null), setItem: (k, v) => data.set(k, String(v)) },
  };
  try {
    return fn(data);
  } finally {
    delete globalThis.window;
  }
}

test("first-time user gets small", () => {
  withStorage({}, () => assert.equal(readStoredAgentView(), "small"));
});

test("invalid stored value falls back to small", () => {
  withStorage({ [AGENT_VIEW_STORAGE_KEY]: "huge" }, () => assert.equal(readStoredAgentView(), "small"));
  assert.equal(normalizeAgentView(undefined), "small");
});

test("stored choice survives a reload; old keys are ignored", () => {
  withStorage({ "aidashboard.agentMetricsRange": "last7Days" }, () => {
    assert.equal(readStoredAgentView(), "small");
    storeAgentView("medium");
    assert.equal(readStoredAgentView(), "medium");
    storeAgentView("full");
    assert.equal(readStoredAgentView(), "full");
  });
});

test("unavailable storage falls back to small", () => {
  globalThis.window = {};
  try {
    assert.equal(readStoredAgentView(), "small");
    storeAgentView("full");
  } finally {
    delete globalThis.window;
  }
});

test("each view shows exactly its fields", () => {
  assert.deepEqual(agentViewFields("full"), { role: true, projects: true, errorIcon: true, modelLine: true, metrics: true });
  assert.deepEqual(agentViewFields("medium"), { role: true, projects: true, errorIcon: true, modelLine: false, metrics: false });
  assert.deepEqual(agentViewFields("small"), { role: false, projects: false, errorIcon: false, modelLine: false, metrics: false });
});

test("none view is valid and hides every field", () => {
  assert.equal(normalizeAgentView("none"), "none");
  assert.deepEqual(agentViewFields("none"), { role: false, projects: false, errorIcon: false, modelLine: false, metrics: false });
});

test("AGENT_VIEWS lists full, medium, small, none", () => {
  assert.deepEqual(AGENT_VIEWS, ["full", "medium", "small", "none"]);
});

test("none survives a store/read round-trip", () => {
  withStorage({}, (data) => {
    storeAgentView("none");
    assert.equal(data.get(AGENT_VIEW_STORAGE_KEY), "none");
    assert.equal(readStoredAgentView(), "none");
  });
});
