import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { apiFetch } from "./auth.jsx";
import { TASK_TEMPLATES_CHANGED_EVENT } from "./agentApi.js";
import { ProjectSelectionProvider } from "./useProjectSelection.jsx";
import { createProjectSelectionStore } from "./projectSelectionStore.js";
import BacklogTemplateBar from "./BacklogTemplateBar.jsx";

const api = vi.hoisted(() => ({
  templates: [],
  canEdit: true,
  post: null,
  postPromise: null,
}));

vi.mock("./auth.jsx", () => ({
  useAuth: () => ({ canEdit: api.canEdit }),
  apiFetch: vi.fn(async (url, options) => {
    if (url === "/api/agent-tasks" && options?.method === "POST") return api.postPromise ?? api.post;
    const data = url === "/api/task-templates" ? api.templates : [{ projectKey: "DFAI" }, { projectKey: "OPS" }, { projectKey: "WEB" }];
    return { ok: true, status: 200, json: async () => data };
  }),
}));

const templates = [
  { id: 1, name: "Bug", description: "Fix it", mode: "task" },
  { id: 2, name: "Design", description: "Discuss it", mode: "sparring" },
];
const okPost = () => ({ ok: true, status: 201, json: async () => ({ key: "DFAI-1" }) });
const posts = () => apiFetch.mock.calls.filter(([u, o]) => u === "/api/agent-tasks" && o?.method === "POST");

function renderBar(selectedKeys, onCreated) {
  const store = createProjectSelectionStore(null);
  store.setProjects(["DFAI", "OPS", "WEB"]);
  store.setSelected(selectedKeys);
  return render(
    <ProjectSelectionProvider store={store}>
      <BacklogTemplateBar onCreated={onCreated} />
    </ProjectSelectionProvider>,
  );
}

beforeEach(() => {
  api.templates = templates;
  api.canEdit = true;
  api.post = okPost();
  api.postPromise = null;
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

it("is not rendered without a selected project", async () => {
  renderBar([]);
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  expect(screen.queryByTestId("backlog-template-bar")).toBeNull();
});

it("is not rendered when canEdit is false", async () => {
  api.canEdit = false;
  renderBar(["DFAI"]);
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  expect(screen.queryByTestId("backlog-template-bar")).toBeNull();
});

it("is not rendered without templates", async () => {
  api.templates = [];
  renderBar(["DFAI"]);
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  expect(screen.queryByTestId("backlog-template-bar")).toBeNull();
});

it("appears when a template is added", async () => {
  api.templates = [];
  renderBar(["DFAI"]);
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  api.templates = templates;
  act(() => {
    window.dispatchEvent(new Event(TASK_TEMPLATES_CHANGED_EVENT));
  });
  expect(await screen.findByTestId("backlog-template-bar")).toBeTruthy();
});

it("shows the Templates: label, Create Task button and section box", async () => {
  renderBar(["DFAI"]);
  const select = await screen.findByTestId("backlog-template-select");
  expect(screen.getByLabelText("Templates:")).toBe(select);
  const button = screen.getByTestId("backlog-template-create");
  expect(button.textContent).toBe("Create Task");
  fireEvent.change(select, { target: { value: "2" } });
  expect(button.textContent).toBe("Create Task");
  const bar = screen.getByTestId("backlog-template-bar");
  for (const c of ["rounded-lg", "bg-white", "shadow", "dark:bg-slate-800"]) {
    expect(bar.className).toContain(c);
  }
});

it("creates straight away with one selected project", async () => {
  const onCreated = vi.fn();
  renderBar(["DFAI"], onCreated);
  const select = await screen.findByTestId("backlog-template-select");
  expect(select.value).toBe("1");
  fireEvent.change(select, { target: { value: "2" } });
  fireEvent.click(screen.getByTestId("backlog-template-create"));
  expect(await screen.findByText("Created DFAI-1")).toBeTruthy();
  expect(screen.getByTestId("backlog-template-status").textContent).toBe("Created DFAI-1");
  expect(onCreated).toHaveBeenCalledTimes(1);
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
  expect(JSON.parse(posts()[0][1].body)).toEqual({
    projectKey: "DFAI",
    title: "Design",
    description: "Discuss it",
    mode: "sparring",
  });
});

it("shows a single-project error under the bar", async () => {
  api.post = { ok: false, status: 400, json: async () => ({ error: "Nope" }) };
  renderBar(["DFAI"]);
  fireEvent.click(await screen.findByTestId("backlog-template-create"));
  const alert = await screen.findByRole("alert");
  expect(alert.textContent).toBe("Nope");
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
});

it("disables Create while the POST is pending", async () => {
  let resolve;
  api.postPromise = new Promise((r) => {
    resolve = r;
  });
  renderBar(["DFAI"]);
  const button = await screen.findByTestId("backlog-template-create");
  fireEvent.click(button);
  await waitFor(() => expect(button.disabled).toBe(true));
  await act(async () => {
    resolve(okPost());
  });
  await waitFor(() => expect(button.disabled).toBe(false));
});

it("opens a dialog with the selected keys for several projects and creates in the chosen one", async () => {
  const onCreated = vi.fn();
  renderBar(["DFAI", "OPS"], onCreated);
  fireEvent.click(await screen.findByTestId("backlog-template-create"));
  const dialog = await screen.findByTestId("backlog-template-dialog");
  expect(dialog.textContent).toContain("Create task from Bug");
  const project = screen.getByTestId("backlog-template-project");
  expect([...project.options].map((o) => o.value)).toEqual(["DFAI", "OPS"]);
  fireEvent.change(project, { target: { value: "OPS" } });
  fireEvent.click(screen.getByTestId("backlog-template-dialog-create"));
  await waitFor(() => expect(screen.queryByTestId("backlog-template-dialog")).toBeNull());
  expect(JSON.parse(posts()[0][1].body).projectKey).toBe("OPS");
  expect(screen.getByTestId("backlog-template-status").textContent).toBe("Created DFAI-1");
  expect(onCreated).toHaveBeenCalledTimes(1);
});

it("closes the dialog without creating on Cancel, x, Escape and backdrop click", async () => {
  renderBar(["DFAI", "OPS"]);
  const open = async () => {
    fireEvent.click(await screen.findByTestId("backlog-template-create"));
    return screen.findByTestId("backlog-template-dialog");
  };
  await open();
  fireEvent.click(screen.getByText("Cancel"));
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
  await open();
  fireEvent.click(screen.getByLabelText("Close"));
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
  const d = await open();
  fireEvent(d, new Event("cancel", { cancelable: true }));
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
  const d2 = await open();
  fireEvent.click(d2);
  expect(screen.queryByTestId("backlog-template-dialog")).toBeNull();
  expect(posts()).toHaveLength(0);
});

it("keeps the dialog open and shows the error inside it", async () => {
  api.post = { ok: false, status: 400, json: async () => ({ error: "Nope" }) };
  renderBar(["DFAI", "OPS"]);
  fireEvent.click(await screen.findByTestId("backlog-template-create"));
  const dialog = await screen.findByTestId("backlog-template-dialog");
  fireEvent.click(screen.getByTestId("backlog-template-dialog-create"));
  const alert = await screen.findByRole("alert");
  expect(dialog.contains(alert)).toBe(true);
  expect(alert.textContent).toBe("Nope");
  expect(screen.getByTestId("backlog-template-dialog")).toBeTruthy();
});
