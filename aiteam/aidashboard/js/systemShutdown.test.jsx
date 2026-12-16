import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const apiFetch = vi.fn();
vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => apiFetch(...a) }));

import { ShutdownProvider, ShutdownStatus } from "./systemShutdown.jsx";

const KEY = "aidashboard.shutdownAcknowledged";

function mockState(body) {
  apiFetch.mockResolvedValue({ ok: true, status: 200, json: async () => body });
}

async function renderStatus() {
  render(
    <ShutdownProvider>
      <ShutdownStatus />
    </ShutdownProvider>,
  );
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
}

beforeEach(() => {
  apiFetch.mockReset();
  window.localStorage.clear();
});
afterEach(cleanup);

it("shows the banner for a requested shutdown", async () => {
  mockState({ shutdown: { id: 1, state: "requested" }, agentsStopped: false });
  await renderStatus();
  const banner = await screen.findByTestId("shutdown-banner");
  expect(banner.textContent).toBe("Shutdown in progress");
  expect(banner.getAttribute("role")).toBe("status");
});

it("shows the stopped text when all agents have stopped", async () => {
  mockState({ shutdown: { id: 1, state: "requested" }, agentsStopped: true });
  await renderStatus();
  expect((await screen.findByTestId("shutdown-banner")).textContent).toBe(
    "Shutdown in progress – all agents have stopped. Start the agents again to finish.",
  );
});

it("shows the restarted dialog; OK hides it and stores the id", async () => {
  mockState({ shutdown: { id: 7, state: "restarted" }, agentsStopped: false });
  await renderStatus();
  const dialog = await screen.findByTestId("restarted-dialog");
  expect(dialog.textContent).toContain("The system has been restarted.");
  fireEvent.click(screen.getByRole("button", { name: "OK" }));
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
  expect(window.localStorage.getItem(KEY)).toBe("7");
});

it("does not show the dialog again for an acknowledged id", async () => {
  window.localStorage.setItem(KEY, "7");
  mockState({ shutdown: { id: 7, state: "restarted" }, agentsStopped: false });
  await renderStatus();
  await new Promise((r) => setTimeout(r, 0));
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
});

it("renders nothing when there is no shutdown", async () => {
  mockState({ shutdown: null, agentsStopped: false });
  await renderStatus();
  await new Promise((r) => setTimeout(r, 0));
  expect(screen.queryByTestId("shutdown-banner")).toBeNull();
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
});
