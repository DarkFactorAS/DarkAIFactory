// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));
vi.mock("./TaskDetail.jsx", () => ({ default: ({ taskKey, onClose, onOpenTask }) => (
  <div data-testid="detail">{taskKey}<button onClick={onClose}>closeDetail</button><button onClick={() => onOpenTask("X-9")}>other</button></div>
) }));
vi.mock("./CompletedDayOverlay.jsx", () => ({ default: ({ day, onClose }) => <div data-testid="overlay">{day}<button onClick={onClose}>closeOverlay</button></div> }));
const selection = vi.hoisted(() => ({ value: { isSelected: () => true, selected: [] } }));
vi.mock("./useProjectSelection.jsx", () => ({ useProjectSelection: () => selection.value }));
import CompletedTasks from "./CompletedTasks.jsx";

let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn();
  vi.stubGlobal("fetch", fetchMock);
  selection.value = { isSelected: () => true, selected: [] };
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const ok = (body) => ({ ok: true, status: 200, headers: { get: () => null }, json: async () => body });

test("shows chart, selects today, lists tasks and opens detail and overlay", async () => {
  selection.value = { isSelected: (k) => k !== "HID", selected: ["DF", "HID"] };
  fetchMock.mockResolvedValue(
    ok([
      { key: "DF-1", summary: "First", completedAt: new Date().toISOString(), costUsd: 1.5, aiDurationMs: 4000 },
      { key: "DF-2", summary: "Second", completedAt: new Date().toISOString() },
      { key: "HID-1", summary: "Hidden", completedAt: new Date().toISOString() },
    ]),
  );
  render(<CompletedTasks />);
  expect(screen.getByRole("status")).toBeTruthy();
  await screen.findByTestId("completed-chart");
  expect(fetchMock.mock.calls[0][0]).toContain("&projects=DF%2CHID");
  expect(screen.getByTestId("completed-tasks-count").textContent).toBe("(2)");
  const bars = screen.getAllByTestId("completed-day-bar");
  const todayBar = bars.find((b) => b.getAttribute("aria-label").includes("(today)"));
  expect(todayBar.title).toContain("Cost: $1.50");
  expect(bars.some((b) => b.title.includes("AI time: N/A"))).toBe(true);
  fireEvent.click(todayBar);
  expect(screen.getAllByTestId("completed-task-row")).toHaveLength(2);
  fireEvent.click(screen.getAllByTestId("completed-task-key")[0]);
  expect(screen.getByTestId("detail")).toBeTruthy();
  fireEvent.click(screen.getByText("other"));
  expect(screen.getByTestId("detail").textContent).toContain("X-9");
  fireEvent.click(screen.getByText("closeDetail"));
  expect(screen.queryByTestId("detail")).toBeNull();
  fireEvent.click(screen.getByTestId("completed-day-all-tasks"));
  expect(screen.getByTestId("overlay")).toBeTruthy();
  fireEvent.click(screen.getByText("closeOverlay"));
  expect(screen.queryByTestId("overlay")).toBeNull();
  fireEvent.click(screen.getByTestId("completed-day-close"));
  expect(screen.queryByTestId("completed-day-panel")).toBeNull();
});

test("empty day shows no tasks", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  fireEvent.click(screen.getAllByTestId("completed-day-bar")[0]);
  expect(screen.getByText("No tasks")).toBeTruthy();
});

test("shows an error", async () => {
  fetchMock.mockResolvedValue({ ok: false, status: 500, headers: { get: () => null }, json: async () => ({}) });
  render(<CompletedTasks />);
  await waitFor(() => expect(screen.getByRole("alert").textContent).toContain("Request failed (500)"));
});
