import { describe, expect, test } from "vitest";
import { workingCapabilitiesByKey } from "./agentApi.js";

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
