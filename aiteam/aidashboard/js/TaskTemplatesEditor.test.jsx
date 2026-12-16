import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  TASK_TEMPLATES_CHANGED_EVENT: "aidashboard:task-templates-changed",
  getTaskTemplates: vi.fn(),
  createTaskTemplate: vi.fn(),
  updateTaskTemplate: vi.fn(),
  deleteTaskTemplate: vi.fn(),
}));

import * as api from "./agentApi.js";
import TaskTemplatesEditor from "./TaskTemplatesEditor.jsx";

const TEMPLATES = [
  { id: 1, name: "Bug fix", description: "Fix it", mode: "task" },
  { id: 2, name: "Design", description: "Discuss it", mode: "sparring" },
];

beforeEach(() => {
  api.getTaskTemplates.mockResolvedValue(TEMPLATES);
  api.createTaskTemplate.mockResolvedValue({});
  api.updateTaskTemplate.mockResolvedValue({});
  api.deleteTaskTemplate.mockResolvedValue(undefined);
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const type = (id, value) => fireEvent.change(document.getElementById(id), { target: { value } });

it("lists names with type labels", async () => {
  render(<TaskTemplatesEditor canEdit={false} />);
  await screen.findByText("Bug fix");
  expect(screen.getByText("Design")).toBeTruthy();
  expect(screen.getByText("Task")).toBeTruthy();
  expect(screen.getByText("Sparring")).toBeTruthy();
});

it("shows the empty message", async () => {
  api.getTaskTemplates.mockResolvedValue([]);
  render(<TaskTemplatesEditor canEdit />);
  await screen.findByText("No task templates configured.");
});

it("is read-only without canEdit", async () => {
  render(<TaskTemplatesEditor canEdit={false} />);
  await screen.findByText("Bug fix");
  expect(screen.queryByTestId("task-template-form")).toBeNull();
  expect(screen.queryByRole("button", { name: /Edit|Remove/ })).toBeNull();
});

it("adds a template with trimmed values and dispatches the changed event", async () => {
  const onChanged = vi.fn();
  window.addEventListener("aidashboard:task-templates-changed", onChanged);
  render(<TaskTemplatesEditor canEdit />);
  await screen.findByText("Bug fix");
  type("task-template-name-input", "  New one ");
  type("task-template-description-input", " Do things\nnow ");
  type("task-template-mode-input", "sparring");
  fireEvent.click(screen.getByRole("button", { name: "Add template" }));
  await waitFor(() => expect(api.createTaskTemplate).toHaveBeenCalledWith("New one", "Do things\nnow", "sparring"));
  await waitFor(() => expect(onChanged).toHaveBeenCalledTimes(1));
  window.removeEventListener("aidashboard:task-templates-changed", onChanged);
  await waitFor(() => expect(document.getElementById("task-template-name-input").value).toBe(""));
});

it("edits a template with PUT", async () => {
  render(<TaskTemplatesEditor canEdit />);
  fireEvent.click(await screen.findByRole("button", { name: "Edit Bug fix" }));
  expect(document.getElementById("task-template-name-input").value).toBe("Bug fix");
  type("task-template-name-input", "Bug fix 2");
  fireEvent.click(screen.getByRole("button", { name: "Save template" }));
  await waitFor(() => expect(api.updateTaskTemplate).toHaveBeenCalledWith(1, "Bug fix 2", "Fix it", "task"));
});

it("asks for confirmation before deleting", async () => {
  render(<TaskTemplatesEditor canEdit />);
  fireEvent.click(await screen.findByRole("button", { name: "Remove Bug fix" }));
  expect(screen.getByText("Remove Bug fix?")).toBeTruthy();
  expect(api.deleteTaskTemplate).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole("button", { name: "Confirm" }));
  await waitFor(() => expect(api.deleteTaskTemplate).toHaveBeenCalledWith(1));
});

it("blocks an empty name or description", async () => {
  render(<TaskTemplatesEditor canEdit />);
  await screen.findByText("Bug fix");
  type("task-template-description-input", "text");
  fireEvent.click(screen.getByRole("button", { name: "Add template" }));
  expect((await screen.findByRole("alert")).textContent).toMatch(/name/);
  type("task-template-name-input", "n");
  type("task-template-description-input", "   ");
  fireEvent.click(screen.getByRole("button", { name: "Add template" }));
  await waitFor(() => expect(screen.getByRole("alert").textContent).toMatch(/description/));
  expect(api.createTaskTemplate).not.toHaveBeenCalled();
});

it("shows a server error", async () => {
  api.createTaskTemplate.mockRejectedValue(new Error("A template with this name already exists."));
  render(<TaskTemplatesEditor canEdit />);
  await screen.findByText("Bug fix");
  type("task-template-name-input", "Bug fix");
  type("task-template-description-input", "x");
  fireEvent.click(screen.getByRole("button", { name: "Add template" }));
  expect((await screen.findByRole("alert")).textContent).toBe("A template with this name already exists.");
});
