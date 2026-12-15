import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", async (importOriginal) => ({
  ...(await importOriginal()),
  listProjects: vi.fn(() => Promise.resolve([])),
  listModels: vi.fn(() => Promise.resolve([])),
  createAgent: vi.fn(() => Promise.resolve({})),
  updateAgent: vi.fn(() => Promise.resolve({})),
  deleteAgent: vi.fn(() => Promise.resolve()),
}));

import AgentEditor from "./AgentEditor.jsx";
import { createAgent, updateAgent } from "./agentApi.js";

const agent = {
  id: 7,
  name: "Steve",
  role: "Dev",
  behavior: "Build",
  llmProvider: "Claude",
  llmModel: null,
  container: null,
  pollIntervalSeconds: 120,
  enabled: true,
  capabilities: [],
  projects: [],
};

beforeEach(() => vi.clearAllMocks());
afterEach(cleanup);

const pollInput = () => screen.getByLabelText("Poll interval", { selector: "input" });
const unitSelect = () => screen.getByLabelText("Poll interval unit");
const save = () => fireEvent.click(screen.getByRole("button", { name: "Save" }));

it("shows 120 s as 2 minutes for an existing agent", async () => {
  render(<AgentEditor agent={agent} onSaved={() => {}} onCancel={() => {}} />);
  expect(pollInput().value).toBe("2");
  expect(unitSelect().value).toBe("minutes");
  await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
});

it("defaults a new agent to 30 seconds", () => {
  render(<AgentEditor agent={null} onSaved={() => {}} onCancel={() => {}} />);
  expect(pollInput().value).toBe("30");
  expect(unitSelect().value).toBe("seconds");
});

it("saves pollIntervalSeconds in seconds", async () => {
  const onSaved = vi.fn();
  render(<AgentEditor agent={agent} onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.change(pollInput(), { target: { value: "3" } });
  fireEvent.change(unitSelect(), { target: { value: "hours" } });
  save();
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(updateAgent).toHaveBeenCalledTimes(1);
  expect(updateAgent.mock.calls[0][0]).toBe(7);
  expect(updateAgent.mock.calls[0][1].pollIntervalSeconds).toBe(10800);
});

it("creates a new agent with pollIntervalSeconds converted from the selected unit", async () => {
  const onSaved = vi.fn();
  render(<AgentEditor agent={null} onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Newbie" } });
  fireEvent.change(screen.getByLabelText("Role"), { target: { value: "Dev" } });
  fireEvent.change(screen.getByLabelText("Behavior"), { target: { value: "Build" } });
  fireEvent.change(pollInput(), { target: { value: "5" } });
  fireEvent.change(unitSelect(), { target: { value: "minutes" } });
  save();
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(createAgent).toHaveBeenCalledTimes(1);
  expect(updateAgent).not.toHaveBeenCalled();
  expect(createAgent.mock.calls[0][0].pollIntervalSeconds).toBe(300);
});

it("saves unchanged 2 minutes as 120 seconds", async () => {
  const onSaved = vi.fn();
  render(<AgentEditor agent={agent} onSaved={onSaved} onCancel={() => {}} />);
  save();
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(updateAgent.mock.calls[0][1].pollIntervalSeconds).toBe(120);
});

it.each([["3"], [""]])("blocks invalid poll interval %j and sends no save", async (value) => {
  render(<AgentEditor agent={agent} onSaved={() => {}} onCancel={() => {}} />);
  fireEvent.change(unitSelect(), { target: { value: "seconds" } });
  fireEvent.change(pollInput(), { target: { value: value } });
  save();
  expect(await screen.findByRole("alert")).toBeTruthy();
  expect(updateAgent).not.toHaveBeenCalled();
  expect(createAgent).not.toHaveBeenCalled();
});
