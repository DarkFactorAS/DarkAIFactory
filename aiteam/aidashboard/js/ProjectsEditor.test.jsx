import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { apiFetch } from "./auth.jsx";
import { PROJECTS_CHANGED_EVENT, TASK_TEMPLATES_CHANGED_EVENT } from "./agentApi.js";
import ProjectsEditor from "./ProjectsEditor.jsx";

const api = vi.hoisted(() => ({
  templates: [],
  post: { ok: true, status: 201, json: async () => ({ key: "DFAI-9" }) },
}));
const projects = [
  { id: 1, projectKey: "DFAI", jiraProjectKey: "", targetRepositoryUrl: "https://github.com/o/r.git", autoMerge: false, websiteUrl: "https://dfai.example.com", subTaskReviewEnabled: true },
  { id: 2, projectKey: "OPS", jiraProjectKey: "", targetRepositoryUrl: "https://github.com/o/s.git", autoMerge: false, reviewEnabled: false },
];

vi.mock("./auth.jsx", () => ({
  apiFetch: vi.fn(async (url, options) => {
    if (url === "/api/agent-tasks" && options?.method === "POST") return api.post;
    const data = url === "/api/task-templates" ? api.templates : projects;
    return { ok: true, status: 200, json: async () => data };
  }),
}));

const templates = [
  { id: 1, name: "Bug", description: "Fix it", mode: "task" },
  { id: 2, name: "Design", description: "Discuss it", mode: "sparring" },
];
const posts = () => apiFetch.mock.calls.filter(([u, o]) => u === "/api/agent-tasks" && o?.method === "POST");

beforeEach(() => {
  api.templates = templates;
  api.post = { ok: true, status: 201, json: async () => ({ key: "DFAI-9" }) };
  HTMLDialogElement.prototype.showModal = vi.fn(function () {
    this.open = true;
  });
  HTMLDialogElement.prototype.close = vi.fn(function () {
    this.open = false;
  });
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

it("hides the controls when there are no templates", async () => {
  api.templates = [];
  render(<ProjectsEditor canEdit />);
  await screen.findByText("DFAI");
  await waitFor(() => expect(apiFetch).toHaveBeenCalledWith("/api/task-templates", expect.anything()));
  expect(screen.queryByLabelText("Template for DFAI")).toBeNull();
  expect(screen.queryByLabelText("Create task from template for DFAI")).toBeNull();
});

it("hides the controls when canEdit is false", async () => {
  render(<ProjectsEditor canEdit={false} />);
  await screen.findByText("DFAI");
  await waitFor(() => expect(apiFetch).toHaveBeenCalledWith("/api/task-templates", expect.anything()));
  expect(screen.queryByLabelText("Template for DFAI")).toBeNull();
  expect(screen.queryByLabelText("Create task from template for DFAI")).toBeNull();
});

it("shows the controls per project", async () => {
  render(<ProjectsEditor canEdit />);
  expect(await screen.findByLabelText("Template for DFAI")).toBeTruthy();
  expect(screen.getByLabelText("Template for OPS")).toBeTruthy();
  expect(screen.getByLabelText("Create task from template for OPS")).toBeTruthy();
});

it("creates a task from the first template and shows the key", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Create task from template for DFAI"));
  await screen.findByText("Created DFAI-9");
  expect(posts()).toHaveLength(1);
  expect(JSON.parse(posts()[0][1].body)).toEqual({
    projectKey: "DFAI",
    title: "Bug",
    description: "Fix it",
    mode: "task",
  });
});

it("creates a sparring task from the selected template", async () => {
  render(<ProjectsEditor canEdit />);
  const select = await screen.findByLabelText("Template for OPS");
  fireEvent.change(select, { target: { value: "2" } });
  fireEvent.click(screen.getByLabelText("Create task from template for OPS"));
  await screen.findByText("Created DFAI-9");
  expect(posts()).toHaveLength(1);
  expect(JSON.parse(posts()[0][1].body)).toEqual({
    projectKey: "OPS",
    title: "Design",
    description: "Discuss it",
    mode: "sparring",
  });
});

it("shows the error of a failed create", async () => {
  api.post = { ok: false, status: 400, json: async () => ({ error: "Nope" }) };
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Create task from template for DFAI"));
  expect((await screen.findByRole("alert")).textContent).toBe("Nope");
  expect(screen.queryByText(/^Created/)).toBeNull();
});

it("reloads the templates when they change", async () => {
  render(<ProjectsEditor canEdit />);
  await screen.findByLabelText("Template for DFAI");
  api.templates = [...templates, { id: 3, name: "Chore", description: "Tidy", mode: "task" }];
  act(() => {
    window.dispatchEvent(new Event(TASK_TEMPLATES_CHANGED_EVENT));
  });
  await waitFor(() => expect(screen.getAllByRole("option", { name: "Chore" }).length).toBe(2));
});

const writes = (method) => apiFetch.mock.calls.filter(([u, o]) => u.startsWith("/api/settings/projects") && o?.method === method);
const projectGets = () => apiFetch.mock.calls.filter(([u, o]) => u === "/api/settings/projects" && (!o?.method || o.method === "GET"));
const openAdd = async () => {
  await screen.findByText("DFAI");
  fireEvent.click(screen.getByTestId("add-project-tile"));
};

it("shows the Add Project tile for editors and no inline form", async () => {
  render(<ProjectsEditor canEdit />);
  await screen.findByText("DFAI");
  expect(screen.getByTestId("add-project-tile").textContent).toBe("+ Add Project");
  expect(screen.queryByTestId("project-form")).toBeNull();
  expect(screen.queryByTestId("project-editor-dialog")).toBeNull();
});

it("shows no tile when canEdit is false", async () => {
  render(<ProjectsEditor canEdit={false} />);
  await screen.findByText("DFAI");
  expect(screen.queryByTestId("add-project-tile")).toBeNull();
  expect(screen.queryByTestId("project-editor-dialog")).toBeNull();
});

it("opens the dialog titled Edit DFAI when clicking Edit", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  const dialog = screen.getByTestId("project-editor-dialog");
  expect(dialog.textContent).toContain("Edit DFAI");
  expect(screen.getByLabelText("Project key").value).toBe("DFAI");
});

it("renders the Website URL input in the dialog and the website as plain text", async () => {
  render(<ProjectsEditor canEdit />);
  await openAdd();
  const input = screen.getByLabelText("Website URL");
  expect(input.getAttribute("type")).toBe("url");
  expect(input.getAttribute("placeholder")).toBe("https://example.com");
  expect(screen.getByText("Website: https://dfai.example.com")).toBeTruthy();
  expect(screen.queryByText(/Website: $/)).toBeNull();
});

it("creates a project with the entered website URL", async () => {
  render(<ProjectsEditor canEdit />);
  await openAdd();
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEW" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/n.git" } });
  fireEvent.change(screen.getByLabelText("Website URL"), { target: { value: " https://new.example.com " } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  expect(JSON.parse(writes("POST")[0][1].body).websiteUrl).toBe("https://new.example.com");
});

it("pre-fills the website URL when editing and sends the changed value", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  expect(screen.getByLabelText("Website URL").value).toBe("https://dfai.example.com");
  fireEvent.change(screen.getByLabelText("Website URL"), { target: { value: "https://changed.example.com" } });
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(writes("PUT")).toHaveLength(1));
  expect(JSON.parse(writes("PUT")[0][1].body).websiteUrl).toBe("https://changed.example.com");
});

it("sends null when the website URL is empty", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit OPS"));
  expect(screen.getByLabelText("Website URL").value).toBe("");
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(writes("PUT")).toHaveLength(1));
  expect(JSON.parse(writes("PUT")[0][1].body).websiteUrl).toBeNull();
});

it("shows the review checkbox checked for a new project, sends false when toggled off and closes the dialog", async () => {
  render(<ProjectsEditor canEdit />);
  await openAdd();
  const box = screen.getByLabelText("GitHub review required for automerge (main task)");
  expect(box.checked).toBe(true);
  fireEvent.click(box);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEW" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/n.git" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  expect(JSON.parse(writes("POST")[0][1].body).reviewEnabled).toBe(false);
  await waitFor(() => expect(screen.queryByTestId("project-editor-dialog")).toBeNull());
});

it("reflects reviewEnabled when editing and in the list", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit OPS"));
  expect(screen.getByLabelText("GitHub review required for automerge (main task)").checked).toBe(false);
  fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
  expect(screen.queryByTestId("project-editor-dialog")).toBeNull();
  fireEvent.click(screen.getByTestId("add-project-tile"));
  expect(screen.getByLabelText("GitHub review required for automerge (main task)").checked).toBe(true);
  fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
  fireEvent.click(screen.getByLabelText("Edit DFAI"));
  expect(screen.getByLabelText("GitHub review required for automerge (main task)").checked).toBe(true);
  expect(screen.getAllByText(/Review: main on · sub on/)).toHaveLength(1);
  expect(screen.getAllByText(/Review: main off · sub off/)).toHaveLength(1);
});

const MAIN = "GitHub review required for automerge (main task)";
const SUB = "GitHub review blocks merge (sub task)";

it("sub-task checkbox defaults off, is disabled while main is off, and is cleared when main is unchecked", async () => {
  render(<ProjectsEditor canEdit />);
  await openAdd();
  const sub = screen.getByLabelText(SUB);
  expect(sub.checked).toBe(false);
  expect(sub.disabled).toBe(false);
  fireEvent.click(sub);
  expect(sub.checked).toBe(true);
  fireEvent.click(screen.getByLabelText(MAIN));
  expect(sub.checked).toBe(false);
  expect(sub.disabled).toBe(true);
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEW" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/n.git" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  const body = JSON.parse(writes("POST")[0][1].body);
  expect(body.reviewEnabled).toBe(false);
  expect(body.subTaskReviewEnabled).toBe(false);
});

it("sends subTaskReviewEnabled=true when main is on and sub is checked", async () => {
  render(<ProjectsEditor canEdit />);
  await openAdd();
  fireEvent.click(screen.getByLabelText(SUB));
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEW" } });
  fireEvent.change(screen.getByLabelText("Repository URL"), { target: { value: "https://github.com/o/n.git" } });
  fireEvent.click(screen.getByRole("button", { name: "Add project" }));
  await waitFor(() => expect(writes("POST")).toHaveLength(1));
  expect(JSON.parse(writes("POST")[0][1].body).subTaskReviewEnabled).toBe(true);
});

it("editing a project with main on and sub on shows sub checked, and unchecking main sends false in PUT", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  expect(screen.getByLabelText(SUB).checked).toBe(true);
  fireEvent.click(screen.getByLabelText(MAIN));
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(writes("PUT")).toHaveLength(1));
  expect(JSON.parse(writes("PUT")[0][1].body).subTaskReviewEnabled).toBe(false);
});

it("allows editing the key and warns only when it changes", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  const input = screen.getByLabelText("Project key");
  expect(input.readOnly).toBe(false);
  expect(screen.queryByTestId("rename-warning")).toBeNull();
  fireEvent.change(input, { target: { value: " newk " } });
  expect(screen.getByTestId("rename-warning").textContent).toContain("DFAI-n becomes NEWK-n");
  fireEvent.change(input, { target: { value: "DFAI" } });
  expect(screen.queryByTestId("rename-warning")).toBeNull();
});

it("saves a renamed project with the new key and unchanged jira key", async () => {
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEWK" } });
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(writes("PUT")).toHaveLength(1));
  const body = JSON.parse(writes("PUT")[0][1].body);
  expect(body.projectKey).toBe("NEWK");
  expect(body.jiraProjectKey).toBeNull();
});

it("closes the dialog and reloads the projects after a successful save", async () => {
  const changed = vi.fn();
  window.addEventListener(PROJECTS_CHANGED_EVENT, changed);
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  const before = projectGets().length;
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  await waitFor(() => expect(screen.queryByTestId("project-editor-dialog")).toBeNull());
  await waitFor(() => expect(projectGets().length).toBeGreaterThan(before));
  expect(changed).toHaveBeenCalledTimes(1);
  window.removeEventListener(PROJECTS_CHANGED_EVENT, changed);
});

it("shows the Busy error of a rejected rename in the dialog and keeps it open", async () => {
  const busy = "System must be paused";
  render(<ProjectsEditor canEdit />);
  fireEvent.click(await screen.findByLabelText("Edit DFAI"));
  fireEvent.change(screen.getByLabelText("Project key"), { target: { value: "NEWK" } });
  const impl = apiFetch.getMockImplementation();
  apiFetch.mockImplementation(async (url, options) =>
    options?.method === "PUT" ? { ok: false, status: 409, json: async () => ({ error: busy }) } : impl(url, options));
  fireEvent.click(screen.getByRole("button", { name: "Save project" }));
  const alert = await within(screen.getByTestId("project-editor-dialog")).findByRole("alert");
  expect(alert.textContent).toContain(busy);
  expect(screen.getByTestId("project-editor-dialog")).toBeTruthy();
});
