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
  capabilityStrip,
  capabilityTooltip,
  normalizeAgentView,
  readStoredAgentView,
  storeAgentView,
  stripProblems,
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

test("capabilityStrip uses the fixed order regardless of agent order", () => {
  const agents = [mk("b", caps("Jira", "Zeta", "Review")), mk("a", caps("builder", "Alpha", "ScrumMaster"))];
  assert.deepEqual(capabilityStrip(agents, NOW).map((e) => e.capability), ["ScrumMaster", "Builder", "Review", "Jira", "Alpha", "Zeta"]);
  assert.deepEqual(capabilityStrip(null, NOW), []);
});

test("two builders give count 2 with sorted workers", () => {
  const agents = [mk("b", caps("Builder")), mk("a", caps("Builder"))];
  const [e] = capabilityStrip(agents, NOW);
  assert.equal(e.capability, "Builder");
  assert.equal(e.count, 2);
  assert.equal(e.active, false);
  assert.deepEqual(e.workers.map((w) => w.agent), ["a", "b"]);
});

test("running capability is added even when not listed as enabled", () => {
  const agent = mk("a", [{ capability: "Builder", enabled: true }, { capability: "Merge", enabled: false }],
    { state: "Running", heartbeatAt: FRESH, currentCapability: "merge", currentIssueKey: "DFAI-560" });
  const strip = capabilityStrip([agent], NOW);
  const merge = strip.find((e) => e.capability === "Merge");
  assert.equal(merge.active, true);
  assert.deepEqual(merge.workers, [{ agent: "a", issueKey: "DFAI-560", active: true }]);
  assert.equal(strip.find((e) => e.capability === "Builder").workers[0].issueKey, null);
});

test("disabled agents contribute nothing; stale heartbeat is not active", () => {
  const running = { state: "Running", heartbeatAt: FRESH, currentCapability: "Builder", currentIssueKey: "X-1" };
  assert.deepEqual(capabilityStrip([mk("a", caps("Builder"), running, false)], NOW), []);
  const [e] = capabilityStrip([mk("a", caps("Builder"), { ...running, heartbeatAt: STALE })], NOW);
  assert.equal(e.active, false);
  assert.equal(e.workers[0].issueKey, null);
});

test("capabilityTooltip lines", () => {
  const entry = { workers: [
    { agent: "agent1", issueKey: "DFAI-560", active: true },
    { agent: "agent2", issueKey: null, active: true },
    { agent: "agent3", issueKey: null, active: false },
  ] };
  assert.equal(capabilityTooltip(entry), "agent1: DFAI-560\nagent2: running\nagent3");
});

test("stripProblems finds offline agents and fresh errors", () => {
  const agents = [
    mk("c", [], { state: "Idle", heartbeatAt: STALE }),
    mk("a", [], null),
    mk("b", [], { state: "Idle", heartbeatAt: FRESH, lastError: { message: "boom" } }),
    mk("d", [], { state: "Idle", heartbeatAt: FRESH }),
    mk("e", [], null, false),
  ];
  assert.deepEqual(stripProblems(agents, NOW), { offline: ["a", "c"], errors: [{ agent: "b", error: { message: "boom" } }] });
  assert.deepEqual(stripProblems([agents[3]], NOW), { offline: [], errors: [] });
  assert.deepEqual(stripProblems(null, NOW), { offline: [], errors: [] });
});
