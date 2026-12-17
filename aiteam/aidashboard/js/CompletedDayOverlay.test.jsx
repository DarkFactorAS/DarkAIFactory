// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));
import CompletedDayOverlay, { localDayWindow, mergeLocalDay } from "./CompletedDayOverlay.jsx";

let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn();
  vi.stubGlobal("fetch", fetchMock);
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const noon = new Date(2024, 4, 10, 12, 30).toISOString();
const ok = (body) => ({ ok: true, status: 200, json: async () => body });

test("localDayWindow and mergeLocalDay", () => {
  expect(localDayWindow("nonsense")).toBeNull();
  const w = localDayWindow("2024-05-10");
  expect(w.end - w.start).toBeGreaterThan(0);
  expect(w.offsets.length).toBeGreaterThan(0);
  const inDay = { key: "B-1", completedAt: noon };
  const later = { key: "A-1", completedAt: new Date(2024, 4, 10, 15).toISOString() };
  const outside = { key: "C-1", completedAt: new Date(2024, 4, 12).toISOString() };
  const undated = { key: "D-1" };
  const undated2 = { key: "A-0" };
  const merged = mergeLocalDay([[inDay, later, outside, undated, null, "x", undated2], [inDay], "bad"], w);
  expect(merged.map((m) => m.key)).toEqual(["A-1", "B-1", "A-0", "D-1"]);
  expect(mergeLocalDay([[{ key: "Z", completedAt: "2000-01-01T00:00:00Z" }]], null)).toHaveLength(1);
  const same = mergeLocalDay([[{ key: "b", completedAt: noon }, { key: "a", completedAt: noon }]], w);
  expect(same.map((m) => m.key)).toEqual(["a", "b"]);
});

test("renders masters with subtasks, keyboard handling and close", async () => {
  fetchMock.mockResolvedValue(
    ok([
      {
        key: "DF-1", id: 5, title: "Master", description: "Does things", costUsd: 1, aiDurationMs: 2000, completedAt: noon,
        subtasks: [{ key: "DF-2", title: "Sub", costUsd: 0.5, aiDurationMs: 1000 }],
      },
      { key: "DF-3", title: "Solo", subtasks: [] },
    ]),
  );
  const onClose = vi.fn();
  render(<CompletedDayOverlay day="2024-05-10" onClose={onClose} projects={["DF", "X"]} />);
  expect(screen.getByText("Loading...")).toBeTruthy();
  await screen.findByText("Master");
  expect(fetchMock.mock.calls[0][0]).toContain("projects=DF%2CX");
  expect(screen.getByTestId("completed-day-time")).toBeTruthy();
  const toggle = screen.getByTestId("completed-day-subtasks-toggle");
  expect(toggle.textContent).toContain("Show 1 subtask");
  fireEvent.click(toggle);
  expect(screen.getByTestId("completed-day-subtask")).toBeTruthy();
  expect(toggle.textContent).toContain("Hide");

  // focus trap
  const dialog = screen.getByRole("dialog");
  const buttons = dialog.querySelectorAll("button");
  const first = buttons[0];
  const last = buttons[buttons.length - 1];
  last.focus();
  fireEvent.keyDown(window, { key: "Tab" });
  expect(document.activeElement).toBe(first);
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true });
  expect(document.activeElement).toBe(last);
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true }); // last -> not first: native
  document.body.focus();
  fireEvent.keyDown(window, { key: "Tab" });
  expect(document.activeElement).toBe(first);
  document.body.focus();
  fireEvent.keyDown(window, { key: "Tab", shiftKey: true });
  expect(document.activeElement).toBe(last);
  fireEvent.keyDown(window, { key: "a" });
  fireEvent.keyDown(window, { key: "Escape" });
  expect(onClose).toHaveBeenCalledTimes(1);
  fireEvent.mouseDown(screen.getByTestId("completed-day-overlay"));
  fireEvent.mouseDown(dialog);
  expect(onClose).toHaveBeenCalledTimes(2);
  fireEvent.click(screen.getByLabelText("Close"));
  expect(onClose).toHaveBeenCalledTimes(3);
});

test("empty and error states", async () => {
  fetchMock.mockResolvedValueOnce(ok([]));
  const { unmount } = render(<CompletedDayOverlay day="2024-05-10" onClose={() => {}} />);
  await screen.findByText("No master tasks completed");
  unmount();
  fetchMock.mockResolvedValueOnce({ ok: false, status: 500, json: async () => ({}) });
  render(<CompletedDayOverlay day="2024-05-10" onClose={() => {}} />);
  expect((await screen.findByRole("alert")).textContent).toContain("Request failed (500)");
});

test("invalid day falls back to a single request without offset", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedDayOverlay day="bogus" onClose={() => {}} />);
  await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
  expect(fetchMock.mock.calls[0][0]).not.toContain("utcOffsetMinutes");
});
