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

const PAUSE = { id: 1, pausedAt: "t", pausedBy: "a", resumedAt: null, resumedBy: null };

it("shows Draining… while paused and agents are still running", async () => {
  mockState({ shutdown: { id: 1, state: "requested" }, pause: PAUSE, agentsPaused: false });
  await renderStatus();
  const banner = await screen.findByTestId("shutdown-banner");
  expect(banner.textContent).toBe("Draining…");
  expect(banner.getAttribute("role")).toBe("status");
});

it("shows Paused when all agents are paused", async () => {
  mockState({ shutdown: null, pause: PAUSE, agentsPaused: true });
  await renderStatus();
  expect((await screen.findByTestId("shutdown-banner")).textContent).toBe("Paused");
});

it("shows no banner once the pause is resumed", async () => {
  mockState({ shutdown: null, pause: { ...PAUSE, resumedAt: "t2" }, agentsPaused: false });
  await renderStatus();
  await new Promise((r) => setTimeout(r, 0));
  expect(screen.queryByTestId("shutdown-banner")).toBeNull();
});

it("shows the restarted dialog; OK hides it and stores the id", async () => {
  mockState({ shutdown: { id: 7, state: "restarted" } });
  await renderStatus();
  const dialog = await screen.findByTestId("restarted-dialog");
  expect(dialog.textContent).toContain("The system has been restarted.");
  fireEvent.click(screen.getByRole("button", { name: "OK" }));
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
  expect(window.localStorage.getItem(KEY)).toBe("7");
});

it("does not show the dialog again for an acknowledged id", async () => {
  window.localStorage.setItem(KEY, "7");
  mockState({ shutdown: { id: 7, state: "restarted" } });
  await renderStatus();
  await new Promise((r) => setTimeout(r, 0));
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
});

it("renders nothing when there is no shutdown", async () => {
  mockState({ shutdown: null });
  await renderStatus();
  await new Promise((r) => setTimeout(r, 0));
  expect(screen.queryByTestId("shutdown-banner")).toBeNull();
  expect(screen.queryByTestId("restarted-dialog")).toBeNull();
});
