// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  createProject: vi.fn(),
  updateProject: vi.fn(),
  deleteProject: vi.fn(),
  getProjects: vi.fn(() => Promise.resolve([])),
  PROJECTS_CHANGED_EVENT: "projects-changed",
  TASK_TEMPLATES_CHANGED_EVENT: "task-templates-changed",
  getTaskTemplates: vi.fn(() => Promise.resolve([])),
}));
import { createProject, updateProject } from "./agentApi.js";
import ProjectEditorDialog from "./ProjectEditorDialog.jsx";

const project = {
  id: 7,
  projectKey: "DFAI",
  jiraProjectKey: "JK",
  targetRepositoryUrl: "https://github.com/org/repo.git",
  websiteUrl: "https://example.com",
  autoMerge: true,
  reviewEnabled: false,
};

beforeEach(() => {
  vi.clearAllMocks();
  HTMLDialogElement.prototype.showModal = vi.fn(function () {
    this.open = true;
  });
  HTMLDialogElement.prototype.close = vi.fn(function () {
    this.open = false;
  });
});
afterEach(cleanup);

test("renders nothing when closed", () => {
  const { container } = render(<ProjectEditorDialog open={false} />);
  expect(container.innerHTML).toBe("");
});

test("create mode starts empty and focuses the key input", () => {
  render(<ProjectEditorDialog open onSaved={() => {}} onCancel={() => {}} />);
  expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
  expect(screen.getByRole("heading", { name: "Add project" })).toBeTruthy();
  const keyInput = screen.getByLabelText("Project key");
  expect(keyInput.value).toBe("");
  expect(screen.getByLabelText("Jira key").value).toBe("");
  expect(screen.getByLabelText("Repository URL").value).toBe("");
  expect(screen.getByLabelText("Website URL").value).toBe("");
  expect(screen.getByLabelText("GitHub review required for automerge (main task)").checked).toBe(true);
  expect(screen.getByLabelText("Auto merge").checked).toBe(false);
  expect(screen.getByLabelText("GitHub review blocks merge (sub task)").checked).toBe(false);
  expect(document.activeElement).toBe(keyInput);
});

test("edit mode pre-fills values", () => {
  render(<ProjectEditorDialog open project={project} onSaved={() => {}} onCancel={() => {}} />);
  expect(screen.getByRole("heading", { name: "Edit DFAI" })).toBeTruthy();
  expect(screen.getByLabelText("Project key").value).toBe("DFAI");
  expect(screen.getByLabelText("Jira key").value).toBe("JK");
  expect(screen.getByLabelText("Repository URL").value).toBe(project.targetRepositoryUrl);
  expect(screen.getByLabelText("Website URL").value).toBe("https://example.com");
  expect(screen.getByLabelText("Auto merge").checked).toBe(true);
  expect(screen.getByLabelText("GitHub review required for automerge (main task)").checked).toBe(false);
  expect(screen.getByRole("button", { name: "Save project" })).toBeTruthy();
});

test("sub-task checkbox is disabled when main review is off", () => {
  render(<ProjectEditorDialog open project={project} onSaved={() => {}} onCancel={() => {}} />);
  const sub = screen.getByLabelText("GitHub review blocks merge (sub task)");
  expect(sub.disabled).toBe(true);
  fireEvent.click(screen.getByLabelText("GitHub review required for automerge (main task)"));
  expect(sub.disabled).toBe(false);
});

test("rename warning appears only when the key changes", () => {
  render(<ProjectEditorDialog open project={project} onSaved={() => {}} onCancel={() => {}} />);
  expect(screen.queryByTestId("rename-warning")).toBeNull();
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "new" } });
  expect(screen.getByTestId("rename-warning").textContent).toContain("DFAI-n becomes NEW-n");
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "dfai" } });
  expect(screen.queryByTestId("rename-warning")).toBeNull();
});

test("invalid key shows the validation message and skips the API", () => {
  const onSaved = vi.fn();
  render(<ProjectEditorDialog open onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "1bad" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  expect(screen.getByRole("alert").textContent).toContain("The project key must start with a letter");
  expect(createProject).not.toHaveBeenCalled();
  expect(onSaved).not.toHaveBeenCalled();
});

test("successful create calls createProject with trimmed args then onSaved", async () => {
  createProject.mockResolvedValue({});
  const onSaved = vi.fn();
  render(<ProjectEditorDialog open onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: " abc " } });
  fireEvent.change(screen.getByLabelText("Jira key"), { target: { value: " jk " } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: " https://github.com/o/r.git " } });
  fireEvent.change(screen.getByLabelText("Website URL"), { target: { value: "https://x.example " } });
  fireEvent.click(screen.getByLabelText("Auto merge"));
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(onSaved).toHaveBeenCalledWith());
  expect(createProject).toHaveBeenCalledWith("abc", "jk", "https://github.com/o/r.git", true, "https://x.example", true, false);
});

test("successful edit calls updateProject with the id then onSaved", async () => {
  updateProject.mockResolvedValue({});
  const onSaved = vi.fn();
  render(<ProjectEditorDialog open project={project} onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(onSaved).toHaveBeenCalledWith());
  expect(updateProject).toHaveBeenCalledWith(
    7, "DFAI", "JK", "https://github.com/org/repo.git", true, "https://example.com", false, false,
  );
});

test("API rejection shows the message and keeps the dialog open", async () => {
  createProject.mockRejectedValue(new Error("Key already exists"));
  const onSaved = vi.fn();
  render(<ProjectEditorDialog open onSaved={onSaved} onCancel={() => {}} />);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "ABC" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/r.git" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(screen.getByRole("alert").textContent).toBe("Key already exists"));
  expect(onSaved).not.toHaveBeenCalled();
  expect(screen.getByTestId("project-editor-dialog")).toBeTruthy();
});

test("×, Cancel, backdrop click and cancel event call onCancel", () => {
  const onCancel = vi.fn();
  render(<ProjectEditorDialog open onSaved={() => {}} onCancel={onCancel} />);
  fireEvent.click(screen.getByLabelText("Close project editor"));
  fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
  const dialog = screen.getByTestId("project-editor-dialog");
  fireEvent.click(dialog);
  fireEvent(dialog, new Event("cancel", { cancelable: true }));
  expect(onCancel).toHaveBeenCalledTimes(4);
});

test("cancelling is ignored while saving", async () => {
  let resolve;
  createProject.mockReturnValue(new Promise((r) => { resolve = r; }));
  const onCancel = vi.fn();
  render(<ProjectEditorDialog open onSaved={() => {}} onCancel={onCancel} />);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "ABC" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/r.git" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(screen.getByRole("button", { name: "Cancel" }).disabled).toBe(true));
  fireEvent.click(screen.getByLabelText("Close project editor"));
  fireEvent.click(screen.getByTestId("project-editor-dialog"));
  fireEvent(screen.getByTestId("project-editor-dialog"), new Event("cancel", { cancelable: true }));
  expect(onCancel).not.toHaveBeenCalled();
  resolve({});
  await waitFor(() => expect(screen.getByRole("button", { name: "Cancel" }).disabled).toBe(false));
});

test("close is called on unmount", () => {
  const { unmount } = render(<ProjectEditorDialog open onSaved={() => {}} onCancel={() => {}} />);
  unmount();
  expect(HTMLDialogElement.prototype.close).toHaveBeenCalled();
});
