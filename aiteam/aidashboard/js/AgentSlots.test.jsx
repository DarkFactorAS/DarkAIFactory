import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import AgentSlots from "./AgentSlots.jsx";
import { POLL_INTERVAL_MS } from "./agentApi.js";

const agents = [
  { id: 1, name: "Steve", role: "Dev", llmProvider: "x", projects: [], capabilities: [{ capability: "Builder", enabled: true }] },
  { id: 2, name: "Anna", role: "Dev", llmProvider: "x", projects: [], capabilities: [] },
];

beforeEach(() => {
  window.localStorage.clear();
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("{}", { status: 200 }))));
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

it("has no Add agent button", () => {
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  expect(screen.queryByRole("button", { name: /add agent/i })).toBeNull();
});

it("has four view selector buttons: Full, Medium, Small, None", () => {
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  const buttons = Array.from(screen.getByTestId("agent-view-selector").querySelectorAll("button"));
  expect(buttons.map((b) => b.textContent)).toEqual(["Full", "Medium", "Small", "None"]);
});

it("selecting None renders zero agent cards", () => {
  window.localStorage.setItem("aidashboard.agentView", "full");
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  expect(screen.getAllByTestId("agent-card")).toHaveLength(2);
  fireEvent.click(screen.getByRole("button", { name: "None" }));
  expect(screen.queryAllByTestId("agent-card")).toHaveLength(0);
});

it("selecting None stops metrics polling", async () => {
  window.localStorage.setItem("aidashboard.agentView", "full");
  vi.useFakeTimers();
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  const fetchMock = globalThis.fetch;
  expect(fetchMock.mock.calls.length).toBeGreaterThan(0);

  fireEvent.click(screen.getByRole("button", { name: "None" }));
  fetchMock.mockClear();

  await act(async () => {
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS * 3);
  });
  expect(fetchMock).not.toHaveBeenCalled();
  expect(vi.getTimerCount()).toBe(0);
});

it("renders no checkbox and no auto-hide text", () => {
  const { container } = render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  expect(screen.queryAllByRole("checkbox")).toHaveLength(0);
  expect(container.querySelector('input[type="checkbox"]')).toBeNull();
  expect(screen.queryByText(/auto-hide/i)).toBeNull();
});

it("always shows Disabled and Offline agents in Full mode", () => {
  const nowMs = Date.now();
  const mixed = [
    { id: 10, name: "Dina", role: "Dev", llmProvider: "x", projects: [], capabilities: [], enabled: false },
    { id: 11, name: "Otto", role: "Dev", llmProvider: "x", projects: [], capabilities: [], enabled: true, status: null },
  ];
  render(<AgentSlots agents={mixed} nowMs={nowMs} error={null} />);
  fireEvent.click(screen.getByRole("button", { name: "Full" }));
  expect(screen.getAllByTestId("agent-card")).toHaveLength(2);
  expect(screen.getByText("Dina")).toBeTruthy();
  expect(screen.getByText("Otto")).toBeTruthy();
  expect(screen.getByText("Disabled")).toBeTruthy();
  expect(screen.getByText("Offline")).toBeTruthy();
});

it("places the view selector after the Agents heading", () => {
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  const heading = screen.getByRole("heading", { name: "Agents" });
  const selector = screen.getByTestId("agent-view-selector");
  expect(heading.compareDocumentPosition(selector) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

const NOW = Date.parse("2026-01-01T12:00:00Z");
const fresh = "2026-01-01T11:59:50Z";
const mk = (id, name, caps, status, extra = {}) => ({
  id, name, role: "RoleX", llmProvider: "x", llmModel: "m", projects: ["ProjA"], enabled: true,
  capabilities: caps.map((capability) => ({ capability, enabled: true })), status, ...extra,
});
const idle = { state: "Idle", heartbeatAt: fresh };
const setView = (v) => window.localStorage.setItem("aidashboard.agentView", v);
const metricsCalls = () => globalThis.fetch.mock.calls.filter((c) => String(c[0]).includes("/api/agents/metrics")).length;

async function renderView(view, list) {
  setView(view);
  render(<AgentSlots agents={list} nowMs={NOW} error={null} />);
  await act(async () => {});
}

it("full renders role, model line, projects", async () => {
  await renderView("full", [mk(1, "agent1", ["Builder"], idle)]);
  expect(screen.getAllByTestId("agent-card")).toHaveLength(1);
  expect(screen.getByText("RoleX")).toBeTruthy();
  expect(screen.getByText(/x \/ m/)).toBeTruthy();
  expect(screen.getByText(/Projects: ProjA/)).toBeTruthy();
});

it("medium renders cards with chips and status badge, no model line", async () => {
  await renderView("medium", [mk(1, "agent1", ["Builder"], null)]);
  expect(screen.getAllByTestId("agent-card")).toHaveLength(1);
  expect(screen.getByText("Builder")).toBeTruthy();
  expect(screen.getByTestId("agent-status").textContent).toBe("Offline");
  expect(screen.queryByTestId("agent-capability-strip")).toBeNull();
  expect(screen.queryByText(/x \/ m/)).toBeNull();
});

it("small renders strip with combined and active chips", async () => {
  await renderView("small", [
    mk(1, "agent1", ["Builder"], { state: "Running", heartbeatAt: fresh, currentCapability: "Builder", currentIssueKey: "DFAI-560" }),
    mk(2, "agent2", ["Builder", "Planning"], idle),
    mk(3, "agent3", ["Review"], idle, { enabled: false }),
  ]);
  expect(screen.queryAllByTestId("agent-card")).toHaveLength(0);
  const chips = screen.getAllByTestId("agent-strip-capability");
  expect(chips.map((c) => c.textContent)).toEqual(["Planning", "Builder ×2 (active)"]);
  const builder = chips[1];
  expect(builder.getAttribute("aria-current")).toBe("true");
  expect(builder.getAttribute("title")).toContain("agent1: DFAI-560");
  expect(screen.queryByText(/Review/)).toBeNull();
  expect(screen.queryByTestId("agent-strip-offline")).toBeNull();
  expect(screen.queryByTestId("agent-strip-error")).toBeNull();
});

it("small shows offline badge and error icon", async () => {
  await renderView("small", [
    mk(1, "agent1", ["Builder"], { state: "Idle", heartbeatAt: fresh, lastError: { message: "boom", at: fresh } }),
    mk(2, "agent2", ["Builder"], { state: "Idle", heartbeatAt: "2025-01-01T00:00:00Z" }),
  ]);
  expect(screen.getByTestId("agent-strip-offline").textContent).toBe("1 offline");
  expect(screen.getByTestId("agent-strip-error")).toBeTruthy();
});

it("loads metrics only in full view", async () => {
  const list = [mk(1, "agent1", ["Builder"], idle)];
  for (const view of ["medium", "small", "none"]) {
    globalThis.fetch.mockClear();
    await renderView(view, list);
    expect(metricsCalls()).toBe(0);
    cleanup();
  }
  globalThis.fetch.mockClear();
  await renderView("full", list);
  expect(metricsCalls()).toBeGreaterThan(0);
});

it("none renders no cards and no strip", async () => {
  await renderView("none", [mk(1, "agent1", ["Builder"], idle)]);
  expect(screen.queryAllByTestId("agent-card")).toHaveLength(0);
  expect(screen.queryByTestId("agent-capability-strip")).toBeNull();
});
