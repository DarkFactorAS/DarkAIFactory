// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";

const api = vi.hoisted(() => ({ deleteFlag: vi.fn(), deleteFlowStep: vi.fn(), listFlags: vi.fn(), listFlowSteps: vi.fn(), saveFlag: vi.fn(), saveFlowStep: vi.fn() }));
vi.mock("./agentApi.js", () => api);
const auth = vi.hoisted(() => ({ canEdit: true }));
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));
import FlowEditor from "./FlowEditor.jsx";

const steps = [
  { key: "Todo", name: "To do", category: "ToDo", sortOrder: 1, isInitial: true, isSystem: true, jiraStatus: "Open", autoAdvanceTo: "Doing", autoAdvanceWhen: "BlockersDone" },
  { key: "Doing", name: "Doing", category: "InProgress", sortOrder: 2 },
  { key: "Done", name: "Done", category: "Done", sortOrder: 3, autoAdvanceWhen: "BlockersDone", autoAdvanceTo: "Gone" },
];
const flags = [
  { key: "f1", name: "Flag 1", description: "d", isSystem: true },
  { key: "f2", name: "Flag 2" },
];
beforeEach(() => {
  auth.canEdit = true;
  api.listFlowSteps.mockResolvedValue(steps);
  api.listFlags.mockResolvedValue(flags);
  for (const k of ["deleteFlag", "deleteFlowStep", "saveFlag", "saveFlowStep"]) api[k].mockResolvedValue({});
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});
const ready = () => screen.findByTestId("flow-step-Todo");

test("read-only view hides editing controls", async () => {
  auth.canEdit = false;
  render(<FlowEditor />);
  await ready();
  expect(screen.queryByText("Edit")).toBeNull();
  expect(screen.queryByTestId("flow-step-form")).toBeNull();
  expect(screen.getByTestId("flow-step-Todo").textContent).toContain("BlockersDone → Doing");
  expect(screen.getByTestId("flow-step-Done").textContent).toContain("BlockersDone → Gone");
});

test("load error is shown", async () => {
  api.listFlags.mockRejectedValue(new Error("load fail"));
  render(<FlowEditor />);
  expect((await screen.findByRole("alert")).textContent).toBe("load fail");
});

test("moves steps by swapping sort order, ignoring the edges", async () => {
  render(<FlowEditor />);
  await ready();
  fireEvent.click(screen.getByLabelText("Move To do up"));
  expect(api.saveFlowStep).not.toHaveBeenCalled();
  fireEvent.click(screen.getByLabelText("Move To do down"));
  await waitFor(() => expect(api.saveFlowStep).toHaveBeenCalledTimes(2));
  expect(api.saveFlowStep.mock.calls[0][0]).toBe("Todo");
  expect(api.saveFlowStep.mock.calls[0][1].sortOrder).toBe(2);
  expect(api.saveFlowStep.mock.calls[1][1].sortOrder).toBe(1);
});

test("edits, saves and cancels a step, and deletes a non-system step", async () => {
  render(<FlowEditor />);
  const row = await screen.findByTestId("flow-step-Doing");
  fireEvent.click(within(row).getByText("Edit"));
  let edit = screen.getByTestId("flow-step-Doing");
  fireEvent.change(within(edit).getByLabelText("Step name"), { target: { value: "Busy" } });
  fireEvent.change(within(edit).getByLabelText("Category"), { target: { value: "Done" } });
  fireEvent.change(within(edit).getByLabelText("Jira status"), { target: { value: "WIP" } });
  fireEvent.change(within(edit).getByLabelText("Move automatically when"), { target: { value: "PullRequestsMerged" } });
  fireEvent.change(within(edit).getByLabelText("Move automatically to"), { target: { value: "Done" } });
  fireEvent.click(within(edit).getByLabelText("Initial step"));
  fireEvent.click(within(edit).getByText("Save"));
  await waitFor(() => expect(api.saveFlowStep).toHaveBeenCalled());
  expect(api.saveFlowStep.mock.calls[0][1]).toMatchObject({ name: "Busy", category: "Done", jiraStatus: "WIP", autoAdvanceWhen: "PullRequestsMerged", autoAdvanceTo: "Done", isInitial: true });
  await waitFor(() => expect(within(screen.getByTestId("flow-step-Doing")).queryByLabelText("Step name")).toBeNull());
  fireEvent.click(within(screen.getByTestId("flow-step-Doing")).getByText("Edit"));
  fireEvent.click(within(screen.getByTestId("flow-step-Doing")).getByText("Cancel"));
  expect(within(screen.getByTestId("flow-step-Todo")).queryByText("Delete")).toBeNull();
  fireEvent.click(within(screen.getByTestId("flow-step-Doing")).getByText("Delete"));
  await waitFor(() => expect(api.deleteFlowStep).toHaveBeenCalledWith("Doing"));
  fireEvent.click(within(screen.getByTestId("flow-step-Todo")).getByText("Edit"));
  edit = screen.getByTestId("flow-step-Todo");
  expect(within(edit).getByLabelText("Category").disabled).toBe(true);
  api.saveFlowStep.mockRejectedValueOnce(new Error("save fail"));
  fireEvent.click(within(edit).getByText("Save"));
  expect((await screen.findByRole("alert")).textContent).toBe("save fail");
});

test("adds a step with validation", async () => {
  render(<FlowEditor />);
  await ready();
  const form = screen.getByTestId("flow-step-form");
  fireEvent.change(screen.getByLabelText("New step key"), { target: { value: "1bad" } });
  fireEvent.change(screen.getByLabelText("New step name"), { target: { value: " QA " } });
  fireEvent.submit(form);
  expect((await screen.findByRole("alert")).textContent).toContain("must start with a letter");
  fireEvent.change(screen.getByLabelText("New step key"), { target: { value: "QA" } });
  fireEvent.change(screen.getByLabelText("New step category"), { target: { value: "Done" } });
  fireEvent.change(screen.getByLabelText("New step Jira status"), { target: { value: "QA" } });
  fireEvent.submit(form);
  await waitFor(() => expect(api.saveFlowStep).toHaveBeenCalledWith("QA", expect.objectContaining({ name: "QA", category: "Done", jiraStatus: "QA", autoAdvanceTo: null })));
  await waitFor(() => expect(screen.getByLabelText("New step key").value).toBe(""));
});

test("flags: edit into form, save, delete and validation", async () => {
  render(<FlowEditor />);
  await ready();
  expect(within(screen.getByTestId("flag-f1")).queryByText("Delete")).toBeNull();
  fireEvent.click(within(screen.getByTestId("flag-f2")).getByText("Edit"));
  expect(screen.getByLabelText("Flag key").value).toBe("f2");
  fireEvent.change(screen.getByLabelText("Flag name"), { target: { value: " New " } });
  fireEvent.change(screen.getByLabelText("Flag description"), { target: { value: "dd" } });
  fireEvent.submit(screen.getByTestId("flag-form"));
  await waitFor(() => expect(api.saveFlag).toHaveBeenCalledWith("f2", { name: "New", description: "dd" }));
  fireEvent.click(within(screen.getByTestId("flag-f2")).getByText("Delete"));
  await waitFor(() => expect(api.deleteFlag).toHaveBeenCalledWith("f2"));
  fireEvent.change(screen.getByLabelText("Flag key"), { target: { value: "bad key" } });
  fireEvent.change(screen.getByLabelText("Flag name"), { target: { value: "n" } });
  fireEvent.submit(screen.getByTestId("flag-form"));
  expect((await screen.findByRole("alert")).textContent).toContain("flag key");
  fireEvent.change(screen.getByLabelText("Flag key"), { target: { value: "ok" } });
  api.saveFlag.mockRejectedValueOnce(new Error("flag fail"));
  fireEvent.submit(screen.getByTestId("flag-form"));
  expect((await screen.findByRole("alert")).textContent).toBe("flag fail");
});
