import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  getReviewEnabled: vi.fn(),
  saveReviewEnabled: vi.fn(),
}));

import * as api from "./agentApi.js";
import ReviewEnabledEditor from "./ReviewEnabledEditor.jsx";

const box = () => screen.getByTestId("settings-review-enabled");

beforeEach(() => {
  vi.resetAllMocks();
  api.getReviewEnabled.mockResolvedValue({ reviewEnabled: false });
});
afterEach(cleanup);

it("loads false and shows the box unchecked", async () => {
  render(<ReviewEnabledEditor />);
  expect(screen.getByLabelText("GitHub review enabled")).toBe(box());
  await waitFor(() => expect(box().checked).toBe(false));
});

it("keeps the box checked when loading fails", async () => {
  api.getReviewEnabled.mockRejectedValue(new Error("x"));
  render(<ReviewEnabledEditor />);
  await Promise.resolve();
  expect(box().checked).toBe(true);
});

it("saves false after unchecking", async () => {
  api.getReviewEnabled.mockResolvedValue({ reviewEnabled: true });
  api.saveReviewEnabled.mockResolvedValue({ reviewEnabled: false });
  render(<ReviewEnabledEditor />);
  await waitFor(() => expect(api.getReviewEnabled).toHaveBeenCalled());
  fireEvent.click(box());
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => expect(api.saveReviewEnabled).toHaveBeenCalledWith(false));
  await waitFor(() => expect(box().checked).toBe(false));
});

it("shows a save error in role=alert", async () => {
  api.saveReviewEnabled.mockRejectedValue(new Error("nope"));
  render(<ReviewEnabledEditor />);
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
});

it("does not let a late load overwrite the user's toggle", async () => {
  let resolve;
  api.getReviewEnabled.mockReturnValue(new Promise((r) => (resolve = r)));
  render(<ReviewEnabledEditor />);
  fireEvent.click(box());
  expect(box().checked).toBe(false);
  resolve({ reviewEnabled: true });
  await Promise.resolve();
  await Promise.resolve();
  expect(box().checked).toBe(false);
});
