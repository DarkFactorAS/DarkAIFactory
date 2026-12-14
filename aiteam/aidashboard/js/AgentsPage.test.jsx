import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import AgentsPage from "./AgentsPage.jsx";
import App from "./App.jsx";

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

it("App wires reloadAgents into the Agents page: deleting an agent refetches /api/agents", async () => {
  const calls = [];
  const agents = [{ id: 1, name: "Steve", capabilities: [] }];
  const json = (body) => new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });
  vi.stubGlobal(
    "fetch",
    vi.fn((url, options = {}) => {
      const method = options.method ?? "GET";
      calls.push(`${method} ${url}`);
      if (url === "/api/auth/me") return Promise.resolve(json({ username: "tester" }));
      if (url === "/api/agents" && method === "GET") return Promise.resolve(json(agents));
      if (method === "DELETE") return Promise.resolve(json({}));
      return Promise.resolve(json([]));
    }),
  );
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Agents" }));
  fireEvent.click(await screen.findByRole("button", { name: "Delete" }));
  const before = calls.filter((c) => c === "GET /api/agents").length;
  fireEvent.click(await screen.findByTestId("agent-delete-confirm"));
  await waitFor(() => expect(calls).toContain("DELETE /api/agents/1"));
  await waitFor(() => expect(calls.filter((c) => c === "GET /api/agents").length).toBeGreaterThan(before));
});

it("hides drag handles for non-editors", () => {
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("{}", { status: 200 }))));
  const agents = [{ id: 1, name: "Steve", capabilities: [] }];
  render(<AgentsPage agents={agents} nowMs={Date.now()} error={null} reloadAgents={vi.fn()} />);
  expect(screen.queryAllByTestId("agent-drag-handle").length).toBe(0);
});

it("shows a labelled drag handle per row for authenticated editors", async () => {
  const json = (body) => new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });
  const agents = [
    { id: 1, name: "Steve", capabilities: [] },
    { id: 2, name: "Anna", capabilities: [] },
  ];
  vi.stubGlobal(
    "fetch",
    vi.fn((url) => {
      if (url === "/api/auth/me") return Promise.resolve(json({ username: "tester" }));
      if (url === "/api/agents") return Promise.resolve(json(agents));
      return Promise.resolve(json([]));
    }),
  );
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Agents" }));
  expect(await screen.findByRole("button", { name: "Reorder Steve" })).toBeTruthy();
  expect(screen.getByRole("button", { name: "Reorder Anna" })).toBeTruthy();
});
