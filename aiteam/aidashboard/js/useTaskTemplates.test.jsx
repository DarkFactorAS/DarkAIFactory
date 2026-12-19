import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, renderHook, waitFor } from "@testing-library/react";
import { apiFetch } from "./auth.jsx";
import { TASK_TEMPLATES_CHANGED_EVENT } from "./agentApi.js";
import { useTaskTemplates } from "./useTaskTemplates.js";

const api = vi.hoisted(() => ({
  templates: [],
  getOk: true,
  post: { ok: true, status: 201, json: async () => ({ key: "DFAI-9" }) },
}));

vi.mock("./auth.jsx", () => ({
  apiFetch: vi.fn(async (url, options) => {
    if (url === "/api/agent-tasks" && options?.method === "POST") return api.post;
    return { ok: api.getOk, status: api.getOk ? 200 : 500, json: async () => api.templates };
  }),
}));

const first = [{ id: 1, name: "Bug", description: "Fix it", mode: "task" }];
const second = [...first, { id: 2, name: "Design", description: "Discuss it", mode: "sparring" }];

beforeEach(() => {
  api.templates = first;
  api.getOk = true;
  api.post = { ok: true, status: 201, json: async () => ({ key: "DFAI-9" }) };
});

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

it("loads templates on mount", async () => {
  const { result } = renderHook(() => useTaskTemplates());
  await waitFor(() => expect(result.current.templates).toEqual(first));
});

it("reloads templates when the changed event fires", async () => {
  const { result } = renderHook(() => useTaskTemplates());
  await waitFor(() => expect(result.current.templates).toEqual(first));
  api.templates = second;
  act(() => {
    window.dispatchEvent(new Event(TASK_TEMPLATES_CHANGED_EVENT));
  });
  await waitFor(() => expect(result.current.templates).toEqual(second));
});

it("gives an empty list when the GET fails", async () => {
  api.getOk = false;
  const { result } = renderHook(() => useTaskTemplates());
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  expect(result.current.templates).toEqual([]);
});

it("posts the task and resolves with it", async () => {
  const { result } = renderHook(() => useTaskTemplates());
  const task = await result.current.createFromTemplate(first[0], "DFAI");
  expect(task).toEqual({ key: "DFAI-9" });
  const [, options] = apiFetch.mock.calls.find(([u, o]) => u === "/api/agent-tasks" && o?.method === "POST");
  expect(JSON.parse(options.body)).toEqual({
    projectKey: "DFAI",
    title: "Bug",
    description: "Fix it",
    mode: "task",
  });
});

it("rejects with the server error when create fails", async () => {
  api.post = { ok: false, status: 400, json: async () => ({ error: "Bad" }) };
  const { result } = renderHook(() => useTaskTemplates());
  await expect(result.current.createFromTemplate(first[0], "DFAI")).rejects.toThrow("Bad");
});
