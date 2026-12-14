import { describe, expect, test } from "vitest";
import { compareAgents, workingCapabilitiesByKey } from "./agentApi.js";

const NOW = Date.parse("2026-01-01T12:00:00Z");
const agent = (issueKey, capability, over = {}) => ({
  enabled: true,
  status: { state: "Running", heartbeatAt: new Date(NOW).toISOString(), currentIssueKey: issueKey, currentCapability: capability, ...over.status },
  ...over.agent,
});

describe("workingCapabilitiesByKey", () => {
  test("two agents on the same key with different capabilities", () => {
    const map = workingCapabilitiesByKey([agent("DFAI-1", "Review"), agent("DFAI-1", "Builder")], NOW);
    expect(map.get("dfai-1")).toEqual(["Builder", "Review"]);
  });

  test("same capability is de-duplicated", () => {
    const map = workingCapabilitiesByKey([agent("DFAI-1", "Builder"), agent("dfai-1", "Builder")], NOW);
    expect(map.get("dfai-1")).toEqual(["Builder"]);
    expect(map.size).toBe(1);
  });

  test("non-working agent is ignored", () => {
    const idle = agent("DFAI-1", "Builder", { status: { state: "Idle" } });
    const disabled = agent("DFAI-2", "Builder", { agent: { enabled: false } });
    expect(workingCapabilitiesByKey([idle, disabled], NOW).size).toBe(0);
  });

  test("capability outside WORK_CAPABILITIES is ignored", () => {
    expect(workingCapabilitiesByKey([agent("DFAI-1", "Jira"), agent("DFAI-1", "Merge")], NOW).size).toBe(0);
  });

  test("raw casing is preserved", () => {
    const map = workingCapabilitiesByKey([agent("DFAI-1", "BUILDER"), agent("DFAI-1", "planning")], NOW);
    expect(map.get("dfai-1")).toEqual(["BUILDER", "planning"]);
  });
});

describe("compareAgents", () => {
  const sorted = (list) => [...list].sort(compareAgents).map((a) => a.id);

  test("all ordered", () => {
    expect(sorted([{ id: "a", sort_order: 3 }, { id: "b", sort_order: 1 }, { id: "c", sort_order: 2 }])).toEqual(["b", "c", "a"]);
  });

  test("camelCase sortOrder from the API is honored", () => {
    expect(sorted([{ id: "a", sortOrder: 3 }, { id: "b", sortOrder: 1 }, { id: "c", sortOrder: 2 }])).toEqual(["b", "c", "a"]);
  });

  test("camelCase sortOrder: nulls go last", () => {
    expect(sorted([{ id: "a", name: "A" }, { id: "b", name: "B", sortOrder: 5 }, { id: "c", name: "C", sortOrder: 0 }, { id: "d", name: "D", sortOrder: null }]))
      .toEqual(["c", "b", "a", "d"]);
  });

  test("all null falls back to name", () => {
    expect(sorted([{ id: "1", name: "Zed", sort_order: null }, { id: "2", name: "Amy" }])).toEqual(["2", "1"]);
  });

  test("nulls go last in a mix", () => {
    expect(sorted([{ id: "a", name: "A" }, { id: "b", name: "B", sort_order: 5 }, { id: "c", name: "C", sort_order: 0 }, { id: "d", name: "D", sort_order: null }]))
      .toEqual(["c", "b", "a", "d"]);
  });

  test("ties fall back to name then id", () => {
    expect(sorted([{ id: "3", name: "B", sort_order: 1 }, { id: "2", name: "A", sort_order: 1 }, { id: "1", name: "A", sort_order: 1 }])).toEqual(["1", "2", "3"]);
  });
});
