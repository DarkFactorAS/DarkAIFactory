import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import AgentSlots from "./AgentSlots.jsx";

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
  render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);
  expect(screen.getAllByTestId("agent-card")).toHaveLength(2);
  fireEvent.click(screen.getByRole("button", { name: "None" }));
  expect(screen.queryAllByTestId("agent-card")).toHaveLength(0);
});
