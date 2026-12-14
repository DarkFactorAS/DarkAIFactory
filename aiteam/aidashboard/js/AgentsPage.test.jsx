import { afterEach, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import AgentsPage from "./AgentsPage.jsx";

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

it("renders the agents page with mocked props", () => {
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("{}", { status: 200 }))));
  const agents = [{ id: 1, name: "Steve", capabilities: [{ capability: "Builder", enabled: true }] }];
  render(<AgentsPage agents={agents} nowMs={Date.now()} error={null} reloadAgents={vi.fn()} />);
  expect(screen.getByTestId("agents-page")).toBeTruthy();
});

it("App.jsx defines reloadAgents (regression: it was used but undeclared)", () => {
  const src = readFileSync(resolve(process.cwd(), "js/App.jsx"), "utf8");
  expect(src).toMatch(/const reloadAgents\b/);
});
