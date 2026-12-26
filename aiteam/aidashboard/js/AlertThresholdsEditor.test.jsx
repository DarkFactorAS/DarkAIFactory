import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  getWaitingAlertMinutes: vi.fn(),
  saveWaitingAlertMinutes: vi.fn(),
  getStuckTaskMinutes: vi.fn(),
  saveStuckTaskMinutes: vi.fn(),
  getCopilotReviewTimeoutMinutes: vi.fn(),
  saveCopilotReviewTimeoutMinutes: vi.fn(),
}));

import * as api from "./agentApi.js";
import AlertThresholdsEditor from "./AlertThresholdsEditor.jsx";

const waiting = () => screen.getByTestId("settings-waiting-alert-minutes");
const stuck = () => screen.getByTestId("settings-stuck-task-minutes");
const copilot = () => screen.getByTestId("settings-copilot-review-timeout-minutes");
const saveOf = (input) => within(input.closest("form")).getByRole("button", { name: "Save" });

beforeEach(() => {
  vi.resetAllMocks();
  api.getWaitingAlertMinutes.mockResolvedValue({ waitingAlertMinutes: 45 });
  api.getStuckTaskMinutes.mockResolvedValue({ stuckTaskMinutes: 20 });
  api.getCopilotReviewTimeoutMinutes.mockResolvedValue({ copilotReviewTimeoutMinutes: 25 });
});
afterEach(cleanup);

it("populates both inputs from the loaded values", async () => {
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(waiting().value).toBe("45"));
  await waitFor(() => expect(stuck().value).toBe("20"));
  await waitFor(() => expect(copilot().value).toBe("25"));
});

it("keeps defaults when loading fails", async () => {
  api.getWaitingAlertMinutes.mockRejectedValue(new Error("x"));
  api.getStuckTaskMinutes.mockRejectedValue(new Error("x"));
  api.getCopilotReviewTimeoutMinutes.mockRejectedValue(new Error("x"));
  render(<AlertThresholdsEditor />);
  await Promise.resolve();
  expect(waiting().value).toBe("60");
  expect(stuck().value).toBe("10");
  expect(copilot().value).toBe("15");
});

it("disables the matching Save for 0 or empty", async () => {
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(waiting().value).toBe("45"));
  fireEvent.change(waiting(), { target: { value: "0" } });
  expect(saveOf(waiting()).disabled).toBe(true);
  expect(saveOf(stuck()).disabled).toBe(false);
  fireEvent.change(stuck(), { target: { value: "" } });
  expect(saveOf(stuck()).disabled).toBe(true);
});

it("saves each field with its own API using a Number", async () => {
  api.saveWaitingAlertMinutes.mockResolvedValue({ waitingAlertMinutes: 30 });
  api.saveStuckTaskMinutes.mockResolvedValue({ stuckTaskMinutes: 5 });
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(waiting().value).toBe("45"));
  fireEvent.change(waiting(), { target: { value: "30" } });
  fireEvent.click(saveOf(waiting()));
  await waitFor(() => expect(api.saveWaitingAlertMinutes).toHaveBeenCalledWith(30));
  expect(api.saveStuckTaskMinutes).not.toHaveBeenCalled();
  fireEvent.change(stuck(), { target: { value: "5" } });
  fireEvent.click(saveOf(stuck()));
  await waitFor(() => expect(api.saveStuckTaskMinutes).toHaveBeenCalledWith(5));
});

it("shows an API error under the right form only", async () => {
  api.saveStuckTaskMinutes.mockRejectedValue(new Error("nope"));
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(stuck().value).toBe("20"));
  fireEvent.click(saveOf(stuck()));
  const alert = await screen.findByRole("alert");
  expect(alert.textContent).toBe("nope");
  expect(within(stuck().closest("form")).getByRole("alert")).toBe(alert);
  expect(within(waiting().closest("form")).queryByRole("alert")).toBeNull();
});

it("accepts 0 for the Copilot review timeout and saves it", async () => {
  api.saveCopilotReviewTimeoutMinutes.mockResolvedValue({ copilotReviewTimeoutMinutes: 0 });
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(copilot().value).toBe("25"));
  fireEvent.change(copilot(), { target: { value: "0" } });
  expect(saveOf(copilot()).disabled).toBe(false);
  fireEvent.click(saveOf(copilot()));
  await waitFor(() => expect(api.saveCopilotReviewTimeoutMinutes).toHaveBeenCalledWith(0));
});

it("disables the Copilot review timeout Save for a negative or empty value", async () => {
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(copilot().value).toBe("25"));
  fireEvent.change(copilot(), { target: { value: "-1" } });
  expect(saveOf(copilot()).disabled).toBe(true);
  fireEvent.change(copilot(), { target: { value: "" } });
  expect(saveOf(copilot()).disabled).toBe(true);
});

it("shows a Copilot review timeout save error under its form", async () => {
  api.saveCopilotReviewTimeoutMinutes.mockRejectedValue(new Error("bad"));
  render(<AlertThresholdsEditor />);
  await waitFor(() => expect(copilot().value).toBe("25"));
  fireEvent.click(saveOf(copilot()));
  const alert = await screen.findByRole("alert");
  expect(within(copilot().closest("form")).getByRole("alert")).toBe(alert);
  expect(alert.textContent).toBe("bad");
});
