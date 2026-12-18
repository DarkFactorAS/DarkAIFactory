import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import LogsPage from "./LogsPage.jsx";

const json = (body, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

let calls;
let logsResponse;
const levels = [{ value: 2, name: "Info" }, { value: 4, name: "Error" }];
const rows = [{ id: 7, created: "2026-01-02T03:04:05", logLevel: 2, levelName: "Info", groupName: "grp", message: "hello" }];

const logCalls = () => calls.filter((u) => u.startsWith("/api/logs?")).map((u) => new URLSearchParams(u.split("?")[1]));

beforeEach(() => {
  window.localStorage.clear();
  calls = [];
  logsResponse = () => json({ items: rows, total: 120, page: 1, pageSize: 50 });
  vi.stubGlobal("fetch", vi.fn((url) => {
    calls.push(url);
    if (url === "/api/logs/levels") return Promise.resolve(json(levels));
    return Promise.resolve(logsResponse());
  }));
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

it("loads the first page and renders rows and pager", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  const q = logCalls()[0];
  expect(q.get("page")).toBe("1");
  expect(q.get("pageSize")).toBe("50");
  expect(screen.getByText("2026-01-02 03:04:05")).toBeTruthy();
  expect(screen.getByText("Page 1 of 3 (120 entries)")).toBeTruthy();
});

it("pages with Next, Last, Previous and First", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  const pager = within(screen.getByTestId("logs-pager"));
  fireEvent.click(pager.getByText("Next"));
  await waitFor(() => expect(logCalls().at(-1).get("page")).toBe("2"));
  fireEvent.click(pager.getByText("Last"));
  await waitFor(() => expect(logCalls().at(-1).get("page")).toBe("3"));
  fireEvent.click(pager.getByText("Previous"));
  await waitFor(() => expect(logCalls().at(-1).get("page")).toBe("2"));
  fireEvent.click(pager.getByText("First"));
  await waitFor(() => expect(logCalls().at(-1).get("page")).toBe("1"));
});

it("debounces text filters, resets to page 1, and clears", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  fireEvent.click(within(screen.getByTestId("logs-pager")).getByText("Next"));
  await waitFor(() => expect(logCalls().at(-1).get("page")).toBe("2"));
  const before = logCalls().length;
  fireEvent.change(screen.getByTestId("logs-filter-group"), { target: { value: "abc" } });
  fireEvent.change(screen.getByTestId("logs-filter-id"), { target: { value: "1" } });
  fireEvent.change(screen.getByTestId("logs-filter-message"), { target: { value: "m" } });
  expect(logCalls().length).toBe(before);
  await waitFor(() => expect(logCalls().length).toBe(before + 1));
  const q = logCalls().at(-1);
  expect(q.get("message")).toBe("m");
  expect(q.get("page")).toBe("1");
  fireEvent.click(screen.getByTestId("logs-clear-filters"));
  await waitFor(() => expect(logCalls().at(-1).get("message")).toBeNull());
  expect(screen.getByTestId("logs-filter-id").value).toBe("");
});

it("lists levels and sends loglevel", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  await screen.findByText("Error");
  const select = screen.getByTestId("logs-filter-level");
  expect([...select.options].map((o) => o.text)).toEqual(["All", "Info", "Error"]);
  fireEvent.change(select, { target: { value: "4" } });
  await waitFor(() => expect(logCalls().at(-1).get("loglevel")).toBe("4"));
});

it("sends dates and blocks From later than To", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  fireEvent.change(screen.getByTestId("logs-filter-from"), { target: { value: "2026-01-01T00:00:01" } });
  await waitFor(() => expect(logCalls().at(-1).get("createdFrom")).toMatch(/^2026-01-01T00:00:01/));
  fireEvent.change(screen.getByTestId("logs-filter-to"), { target: { value: "2026-01-03T00:00:01" } });
  await waitFor(() => expect(logCalls().at(-1).get("createdTo")).toMatch(/^2026-01-03T00:00:01/));
  const count = logCalls().length;
  fireEvent.change(screen.getByTestId("logs-filter-to"), { target: { value: "2025-01-01T00:00:01" } });
  expect(await screen.findByTestId("logs-range-error")).toBeTruthy();
  expect(logCalls().length).toBe(count);
});

it("shows API errors and keeps rows; refresh reloads", async () => {
  render(<LogsPage />);
  await screen.findAllByTestId("logs-row");
  logsResponse = () => json({ error: "boom" }, 400);
  fireEvent.click(screen.getByTestId("logs-refresh"));
  expect((await screen.findByTestId("logs-error")).textContent).toBe("boom");
  expect(screen.getAllByTestId("logs-row").length).toBe(1);
});

it("shows empty state", async () => {
  logsResponse = () => json({ items: [], total: 0, page: 1, pageSize: 50 });
  render(<LogsPage />);
  expect(await screen.findByText("No log entries.")).toBeTruthy();
  expect(screen.getByText("Page 1 of 1 (0 entries)")).toBeTruthy();
});
