import { test } from "vitest";
import assert from "node:assert/strict";
import { register } from "node:module";

// agentApi.js imports .jsx modules that plain node cannot load; stub them for this test.
register(
  "data:text/javascript," +
    encodeURIComponent(`
export async function load(url, context, next) {
  if (url.endsWith(".jsx")) {
    return { format: "module", shortCircuit: true, source: "export const request = async () => {}; export const apiFetch = async () => {};" };
  }
  return next(url, context);
}`),
);

const {
  AGENT_VIEWS,
  AGENT_VIEW_STORAGE_KEY,
  agentViewFields,
  agentStrip,
  normalizeAgentView,
  readStoredAgentView,
  storeAgentView,
} = await import("./agentView.js");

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
  assert.deepEqual(agentViewFields("full"), { cards: true, strip: false, role: true, projects: true, errorIcon: true, modelLine: true, metrics: true });
  assert.deepEqual(agentViewFields("medium"), { cards: true, strip: false, role: false, projects: false, errorIcon: false, modelLine: false, metrics: false });
  assert.deepEqual(agentViewFields("small"), { cards: false, strip: true, role: false, projects: false, errorIcon: false, modelLine: false, metrics: false });
  assert.deepEqual(agentViewFields("bogus"), agentViewFields("small"));
});

test("none view is valid and hides everything", () => {
  assert.equal(normalizeAgentView("none"), "none");
  assert.deepEqual(agentViewFields("none"), { cards: false, strip: false, role: false, projects: false, errorIcon: false, modelLine: false, metrics: false });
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

const NOW = Date.parse("2026-01-01T12:00:00Z");
const FRESH = "2026-01-01T11:59:50Z";
const STALE = "2026-01-01T11:00:00Z";
const caps = (...names) => names.map((name) => ({ capability: name, enabled: true }));
const mk = (name, capabilities, status, enabled = true) => ({ name, enabled, capabilities, status });

const RUNNING = { state: "Running", heartbeatAt: FRESH, currentIssueKey: "DFAI-1" };
const strip1 = (agent) => agentStrip([agent], NOW)[0];

test("agentStrip states", () => {
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH }, false)).state, "disabled");
  assert.equal(strip1(mk("a", [], RUNNING)).state, "working");
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: STALE })).state, "offline");
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH })).state, "idle");
  assert.equal(strip1(mk("a", [], { state: "Stopping", heartbeatAt: FRESH })).state, "idle");
});

test("agentStrip precedence", () => {
  assert.equal(strip1(mk("a", [], null, false)).state, "disabled");
  assert.equal(strip1(mk("a", [], { ...RUNNING, heartbeatAt: STALE })).state, "offline");
});

test("agentStrip error flag", () => {
  const lastError = { message: "boom" };
  assert.equal(strip1(mk("a", [], { ...RUNNING, lastError })).error, true);
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH, lastError })).error, true);
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: STALE, lastError })).error, false);
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH, lastError }, false)).error, false);
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH })).error, false);
});

test("agentStrip sorts like compareAgents without mutating input", () => {
  const agents = [
    { ...mk("c", []), id: 3, sort_order: 1 },
    { ...mk("b", []), id: 2 },
    { ...mk("a", []), id: 1 },
    { ...mk("z", []), id: 4, sort_order: 0 },
  ];
  const before = agents.map((a) => a.name);
  assert.deepEqual(agentStrip(agents, NOW).map((e) => e.name), ["z", "c", "a", "b"]);
  assert.deepEqual(agentStrip(agents, NOW).map((e) => e.key), [4, 3, 1, 2]);
  assert.deepEqual(agents.map((a) => a.name), before);
});

test("agentStrip handles null, empty and null entries; key falls back to name", () => {
  assert.deepEqual(agentStrip(null, NOW), []);
  assert.deepEqual(agentStrip(undefined, NOW), []);
  assert.deepEqual(agentStrip([], NOW), []);
  const out = agentStrip([null, mk("a", []), undefined], NOW);
  assert.equal(out.length, 1);
  assert.equal(out[0].key, "a");
});

test("agentStrip tooltips", () => {
  const working = mk("a", [...caps("Builder", "Review"), { capability: "Merge", enabled: false }], RUNNING);
  assert.equal(strip1(working).tooltip, "Status: Working\nIssue: DFAI-1\nCapabilities: Builder, Review");
  assert.equal(strip1(mk("a", [], { state: "Idle", heartbeatAt: FRESH })).tooltip, "Status: Idle\nCapabilities: none");
  assert.equal(strip1(mk("a", caps("Jira"), { state: "Stopping", heartbeatAt: FRESH })).tooltip, "Status: Stopping\nCapabilities: Jira");
  assert.equal(strip1(mk("a", [], null, false)).tooltip, "Status: Disabled\nCapabilities: none");
  assert.equal(strip1(mk("a", [], null)).tooltip, "Status: Offline\nCapabilities: none");
  const withError = mk("a", caps("Builder"), {
    state: "Idle",
    heartbeatAt: FRESH,
    lastError: { capability: "Builder", issueKey: "DFAI-2", message: "boom" },
  });
  assert.equal(
    strip1(withError).tooltip,
    "Status: Idle\nCapabilities: Builder\nCapability: Builder\nIssue: DFAI-2\nMessage: boom",
  );
});
