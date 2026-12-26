// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));
vi.mock("./CompletedDayOverlay.jsx", () => ({ default: ({ from, to, label, projects, onClose, onOpenTask, suspended }) => <div data-testid="overlay" data-from={from} data-to={to} data-label={label} data-projects={JSON.stringify(projects)} data-suspended={String(!!suspended)}><button onClick={onClose}>closeOverlay</button><button onClick={() => onOpenTask("DF-1")}>openTask</button></div> }));
const selection = vi.hoisted(() => ({ value: { isSelected: () => true, selected: [] } }));
vi.mock("./TaskDetail.jsx", () => ({ default: ({ taskKey, readOnly, onClose }) => <div data-testid="task-detail" data-key={taskKey} data-readonly={String(!!readOnly)}><button onClick={onClose}>closeDetail</button></div> }));
vi.mock("./useProjectSelection.jsx", () => ({ useProjectSelection: () => selection.value }));
import { bucketRange } from "./completedTasksChart.js";
import CompletedTasks from "./CompletedTasks.jsx";
import { POLL_INTERVAL_MS } from "./agentApi.js";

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

const removedIds = ["completed-day-panel", "completed-day-all-tasks", "completed-day-close"];
const expectNoPanel = () => removedIds.forEach((id) => expect(screen.queryByTestId(id)).toBeNull());

test("clicking today's bar opens the overlay directly", async () => {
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
  expect(todayBar.getAttribute("aria-haspopup")).toBe("dialog");
  expect(todayBar.hasAttribute("aria-pressed")).toBe(false);
  expectNoPanel();
  expect(screen.queryByTestId("overlay")).toBeNull();
  fireEvent.click(todayBar);
  expectNoPanel();
  const overlay = screen.getByTestId("overlay");
  const now = new Date();
  const expected = bucketRange("days", { date: new Date(now.getFullYear(), now.getMonth(), now.getDate()) });
  expect(overlay.getAttribute("data-from")).toBe(expected.from);
  expect(overlay.getAttribute("data-to")).toBe(expected.to);
  expect(overlay.getAttribute("data-label")).toBe(now.toLocaleDateString("en-GB", { weekday: "short", day: "numeric", month: "short" }).replace(",", ""));
  expect(overlay.getAttribute("data-projects")).toBe(JSON.stringify(["DF", "HID"]));
  expect(todayBar.hasAttribute("aria-pressed")).toBe(false);
});

test("empty day opens the overlay directly", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  fireEvent.click(screen.getAllByTestId("completed-day-bar")[0]);
  expect(screen.getByTestId("overlay")).toBeTruthy();
  expectNoPanel();
});

test("shows an error", async () => {
  fetchMock.mockResolvedValue({ ok: false, status: 500, headers: { get: () => null }, json: async () => ({}) });
  render(<CompletedTasks />);
  await waitFor(() => expect(screen.getByRole("alert").textContent).toContain("Request failed (500)"));
});

const toggle = () => screen.getByTestId("completed-range-toggle");
const lastUrl = () => fetchMock.mock.calls.at(-1)[0];
const currentMonthLabel = () => new Date().toLocaleDateString("en-US", { month: "long", year: "numeric" });

test("toggle cycles days, weeks, months, days and keeps projects", async () => {
  selection.value = { isSelected: () => true, selected: ["DF"] };
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  expect(lastUrl()).toContain("range=last7Days");
  expect(toggle().getAttribute("data-mode")).toBe("days");
  expect(toggle().getAttribute("aria-label")).toBe("Show last 7 weeks");

  fireEvent.click(toggle());
  await waitFor(() => expect(lastUrl()).toContain("range=last7Weeks"));
  expect(lastUrl()).toContain("&projects=DF");
  expect(toggle().getAttribute("aria-label")).toBe("Show last 7 months");
  await waitFor(() => expect(screen.getAllByTestId("completed-day-letter")[0].textContent).toMatch(/^\d+$/));
  const bars = screen.getAllByTestId("completed-day-bar");
  expect(bars.at(-1).getAttribute("aria-label")).toContain("(this week)");
  expect(screen.getAllByTestId("completed-day-column").at(-1).getAttribute("aria-current")).toBeNull();

  fireEvent.click(toggle());
  await waitFor(() => expect(lastUrl()).toContain("range=last7Months"));
  expect(lastUrl()).toContain("&projects=DF");
  expect(toggle().getAttribute("aria-label")).toBe("Show last 7 days");
  await waitFor(() => expect(screen.getAllByTestId("completed-day-letter")[0].textContent).toMatch(/^[A-Z]$/));
  expect(screen.getAllByTestId("completed-day-bar").at(-1).getAttribute("aria-label")).toContain(`${currentMonthLabel()} (this month)`);

  fireEvent.click(toggle());
  await waitFor(() => expect(lastUrl()).toContain("range=last7Days"));
  expect(lastUrl()).toContain("&projects=DF");
});

test("week and month bars open the overlay with the right range and label", async () => {
  fetchMock.mockResolvedValue(ok([{ key: "DF-1", summary: "First", completedAt: new Date().toISOString() }]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  const now = new Date();
  fireEvent.click(toggle());
  await waitFor(() => expect(screen.getAllByTestId("completed-day-bar").at(-1).getAttribute("aria-label")).toContain("(this week)"));
  fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
  let overlay = screen.getByTestId("overlay");
  const monday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - ((now.getDay() + 6) % 7));
  expect(overlay.getAttribute("data-label")).toMatch(/^Week \d+, \d{4}$/);
  expect(overlay.getAttribute("data-from")).toBe(monday.toISOString());
  expect(overlay.getAttribute("data-to")).toBe(new Date(monday.getFullYear(), monday.getMonth(), monday.getDate() + 7).toISOString());
  expectNoPanel();

  fireEvent.click(toggle());
  expect(screen.queryByTestId("overlay")).toBeNull();
  await waitFor(() => expect(screen.getAllByTestId("completed-day-bar").at(-1).getAttribute("aria-label")).toContain("(this month)"));
  fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
  overlay = screen.getByTestId("overlay");
  expect(overlay.getAttribute("data-label")).toBe(currentMonthLabel());
  expect(overlay.getAttribute("data-from")).toBe(new Date(now.getFullYear(), now.getMonth(), 1).toISOString());
  expect(overlay.getAttribute("data-to")).toBe(new Date(now.getFullYear(), now.getMonth() + 1, 1).toISOString());
});

test("closing the overlay returns focus to the clicked bar", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  const bar = screen.getAllByTestId("completed-day-bar")[2];
  fireEvent.click(bar);
  fireEvent.click(screen.getByText("closeOverlay"));
  expect(screen.queryByTestId("overlay")).toBeNull();
  expect(document.activeElement).toBe(bar);
});

test("changing mode closes the overlay and an open task detail", async () => {
  fetchMock.mockResolvedValue(ok([{ key: "DF-1", summary: "First", completedAt: new Date().toISOString() }]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
  fireEvent.click(screen.getByText("openTask"));
  expect(screen.getByTestId("task-detail").getAttribute("data-key")).toBe("DF-1");
  fireEvent.click(toggle());
  expect(screen.queryByTestId("overlay")).toBeNull();
  expect(screen.queryByTestId("task-detail")).toBeNull();
});

test("a poll with different data keeps the open overlay unchanged", async () => {
  vi.useFakeTimers({ toFake: ["setInterval", "clearInterval", "setTimeout", "clearTimeout"] });
  try {
    fetchMock.mockResolvedValueOnce(ok([{ key: "DF-1", summary: "First", completedAt: new Date().toISOString() }]));
    fetchMock.mockResolvedValue(ok([]));
    render(<CompletedTasks />);
    await vi.advanceTimersByTimeAsync(0);
    fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
    const before = ["data-from", "data-to", "data-label"].map((a) => screen.getByTestId("overlay").getAttribute(a));
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    expect(fetchMock.mock.calls.length).toBeGreaterThan(1);
    expect(screen.getByTestId("completed-tasks-count").textContent).toBe("(0)");
    expect(["data-from", "data-to", "data-label"].map((a) => screen.getByTestId("overlay").getAttribute(a))).toEqual(before);
  } finally {
    vi.useRealTimers();
  }
});

test("day mode polls every 30 s, week mode every 5 minutes", async () => {
  vi.useFakeTimers({ toFake: ["setInterval", "clearInterval", "setTimeout", "clearTimeout"] });
  try {
    fetchMock.mockResolvedValue(ok([]));
    render(<CompletedTasks />);
    await vi.advanceTimersByTimeAsync(0);
    const n0 = fetchMock.mock.calls.length;
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    expect(fetchMock.mock.calls.length).toBeGreaterThan(n0);

    fireEvent.click(toggle());
    await vi.advanceTimersByTimeAsync(0);
    const n1 = fetchMock.mock.calls.length;
    expect(lastUrl()).toContain("range=last7Weeks");
    await vi.advanceTimersByTimeAsync(POLL_INTERVAL_MS);
    expect(fetchMock.mock.calls.length).toBe(n1);
    await vi.advanceTimersByTimeAsync(5 * 60 * 1000);
    expect(fetchMock.mock.calls.length).toBeGreaterThan(n1);
  } finally {
    vi.useRealTimers();
  }
});

test("a key in the overlay opens a read-only detail on top of the suspended overlay", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
  expect(screen.getByTestId("overlay").getAttribute("data-suspended")).toBe("false");
  fireEvent.click(screen.getByText("openTask"));
  const detail = screen.getByTestId("task-detail");
  expect(detail.getAttribute("data-key")).toBe("DF-1");
  expect(detail.getAttribute("data-readonly")).toBe("true");
  expect(screen.getByTestId("overlay").getAttribute("data-suspended")).toBe("true");
  fireEvent.click(screen.getByText("closeDetail"));
  expect(screen.queryByTestId("task-detail")).toBeNull();
  expect(screen.getByTestId("overlay").getAttribute("data-suspended")).toBe("false");
});

test("closing the overlay while the detail is open removes both", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<CompletedTasks />);
  await screen.findByTestId("completed-chart");
  fireEvent.click(screen.getAllByTestId("completed-day-bar").at(-1));
  fireEvent.click(screen.getByText("openTask"));
  fireEvent.click(screen.getByText("closeOverlay"));
  expect(screen.queryByTestId("overlay")).toBeNull();
  expect(screen.queryByTestId("task-detail")).toBeNull();
});
