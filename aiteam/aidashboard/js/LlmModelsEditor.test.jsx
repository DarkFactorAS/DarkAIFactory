import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import LlmModelsEditor from "./LlmModelsEditor.jsx";

const json = (body, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

let models;
let calls;
let override;
let providers;

beforeEach(() => {
  window.localStorage.clear();
  calls = [];
  override = null;
  providers = [
    { provider: "Claude", paused: false },
    { provider: "Copilot", paused: true },
  ];
  models = [
    { id: 1, provider: "Claude", name: "Sonnet", model: "claude-sonnet", isDefault: true, sortOrder: 10, status: "active", agents: [{ id: 5, name: "Steve" }], agentCount: 1 },
    { id: 2, provider: "Claude", name: "Opus", model: "claude-opus", isDefault: false, sortOrder: 20, status: "inactive", agents: [{ id: 6, name: "Anna" }], agentCount: 1 },
    { id: 3, provider: "Copilot", name: "GPT", model: "gpt-x", isDefault: true, sortOrder: 10, status: "active", agents: [], agentCount: 0 },
    { id: 4, provider: "Copilot", name: "Mini", model: "gpt-mini", isDefault: false, sortOrder: 20, status: "active", agents: [], agentCount: 0 },
  ];
  vi.stubGlobal(
    "fetch",
    vi.fn((url, options = {}) => {
      const method = options.method ?? "GET";
      calls.push({ method, url, body: options.body ? JSON.parse(options.body) : null });
      if (url === "/api/llm-providers") return Promise.resolve(json(providers));
      if (override && method !== "GET") return Promise.resolve(override);
      if (method === "PUT" && url.startsWith("/api/llm-providers/")) {
        const provider = url.split("/").pop();
        const paused = JSON.parse(options.body).paused;
        providers = providers.map((p) => p.provider === provider ? { ...p, paused } : p);
        return Promise.resolve(json({ provider, paused }));
      }
      if (method === "GET") return Promise.resolve(json(models));
      if (method === "DELETE") return Promise.resolve(new Response(null, { status: 204 }));
      return Promise.resolve(json({}));
    }),
  );
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const rowOf = async (name) => (await screen.findAllByTestId("llm-row")).find((r) => within(r).queryByText(name));
const call = (method, url) => calls.find((c) => c.method === method && c.url === url);

it("renders models grouped by provider with flags", async () => {
  render(<LlmModelsEditor />);
  const claude = await screen.findByTestId("llm-group-Claude");
  expect(within(claude).getByText("Sonnet")).toBeTruthy();
  expect(within(claude).getByText("Opus")).toBeTruthy();
  expect(within(screen.getByTestId("llm-group-Copilot")).getByText("GPT")).toBeTruthy();
  expect(within(claude).getByTestId("llm-inuse-flag")).toBeTruthy();
  const sonnet = await rowOf("Sonnet");
  expect(within(sonnet).getByText(/Default/)).toBeTruthy();
  expect(within(sonnet).queryByRole("button", { name: "Delete" })).toBeNull();
  expect(within(sonnet).queryByRole("button", { name: "Pause" })).toBeNull();
});

it("adds a model", async () => {
  render(<LlmModelsEditor />);
  fireEvent.click(await screen.findByRole("button", { name: "Add model" }));
  fireEvent.change(screen.getByLabelText("Provider"), { target: { value: "Copilot" } });
  fireEvent.change(screen.getByLabelText("Name"), { target: { value: "New" } });
  fireEvent.change(screen.getByLabelText("Model"), { target: { value: "new-model" } });
  fireEvent.click(screen.getByRole("button", { name: "Create" }));
  await waitFor(() => expect(call("POST", "/api/llm-models")).toBeTruthy());
  expect(call("POST", "/api/llm-models").body).toMatchObject({ provider: "Copilot", name: "New", model: "new-model", status: "active", sortOrder: 30 });
});

it("edits a model", async () => {
  render(<LlmModelsEditor />);
  fireEvent.click(within(await rowOf("Mini")).getByRole("button", { name: "Edit" }));
  fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Mini2" } });
  fireEvent.change(screen.getByLabelText("Status"), { target: { value: "inactive" } });
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => expect(call("PUT", "/api/llm-models/4")).toBeTruthy());
  expect(call("PUT", "/api/llm-models/4").body).toMatchObject({ name: "Mini2", status: "inactive", model: "gpt-mini" });
});

it("deletes a model after confirmation", async () => {
  render(<LlmModelsEditor />);
  fireEvent.click(within(await rowOf("Mini")).getByRole("button", { name: "Delete" }));
  expect(call("DELETE", "/api/llm-models/4")).toBeUndefined();
  fireEvent.click(screen.getByTestId("llm-delete-confirm"));
  await waitFor(() => expect(call("DELETE", "/api/llm-models/4")).toBeTruthy());
});

it("sets a model as default", async () => {
  render(<LlmModelsEditor />);
  fireEvent.click(within(await rowOf("Mini")).getByRole("button", { name: "Set as default" }));
  await waitFor(() => expect(call("POST", "/api/llm-models/4/default")).toBeTruthy());
});

it("shows no Pause or Activate action on model rows", async () => {
  render(<LlmModelsEditor />);
  await rowOf("Mini");
  expect(screen.queryByRole("button", { name: "Pause" })).toBeNull();
  expect(screen.queryByRole("button", { name: "Activate" })).toBeNull();
});

it("shows the paused badge only for paused providers", async () => {
  render(<LlmModelsEditor />);
  expect(await screen.findByTestId("llm-provider-paused-Copilot")).toBeTruthy();
  expect(screen.queryByTestId("llm-provider-paused-Claude")).toBeNull();
});

it("toggles a provider pause on the server and in the UI", async () => {
  render(<LlmModelsEditor />);
  await screen.findByTestId("llm-provider-paused-Copilot");
  expect(screen.getByRole("switch", { name: "Pause Claude" }).getAttribute("aria-checked")).toBe("false");
  fireEvent.click(screen.getByRole("switch", { name: "Pause Claude" }));
  await waitFor(() => expect(call("PUT", "/api/llm-providers/Claude")).toBeTruthy());
  expect(call("PUT", "/api/llm-providers/Claude").body).toEqual({ paused: true });
  expect(await screen.findByTestId("llm-provider-paused-Claude")).toBeTruthy();
  expect(screen.getByRole("switch", { name: "Resume Claude" }).getAttribute("aria-checked")).toBe("true");
  await waitFor(() => expect(screen.getByRole("switch", { name: "Resume Copilot" }).disabled).toBe(false));
  fireEvent.click(screen.getByRole("switch", { name: "Resume Copilot" }));
  await waitFor(() => expect(screen.queryByTestId("llm-provider-paused-Copilot")).toBeNull());
  expect(call("PUT", "/api/llm-providers/Copilot").body).toEqual({ paused: false });
  expect(screen.getByRole("switch", { name: "Pause Copilot" }).getAttribute("aria-checked")).toBe("false");
});

it("keeps the provider state and shows an error when pausing fails", async () => {
  override = json({ error: "Could not pause provider." }, 500);
  render(<LlmModelsEditor />);
  await screen.findByTestId("llm-provider-paused-Copilot");
  fireEvent.click(screen.getByRole("switch", { name: "Pause Claude" }));
  expect((await screen.findByTestId("llm-error")).textContent).toContain("Could not pause provider.");
  expect(screen.getByRole("switch", { name: "Pause Claude" }).getAttribute("aria-checked")).toBe("false");
  expect(screen.queryByTestId("llm-provider-paused-Claude")).toBeNull();
});

it("shows a 409 message with the affected agents", async () => {
  override = json({ error: "The model is used by 1 agent(s) and cannot be deleted.", agents: [{ id: 6, name: "Anna" }] }, 409);
  render(<LlmModelsEditor />);
  fireEvent.click(within(await rowOf("Opus")).getByRole("button", { name: "Delete" }));
  fireEvent.click(screen.getByTestId("llm-delete-confirm"));
  const error = await screen.findByTestId("llm-error");
  expect(error.textContent).toContain("cannot be deleted");
  expect(within(screen.getByTestId("llm-error-agents")).getByText("Anna")).toBeTruthy();
});
