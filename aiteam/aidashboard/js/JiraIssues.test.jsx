// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from "@testing-library/react";

const api = vi.hoisted(() => ({ POLL_INTERVAL_MS: 30000, connectJiraIssue: vi.fn(), importJiraIssue: vi.fn(), jiraIssueUrl: (b, k) => (b && k ? `${b}/browse/${k}` : null) }));
vi.mock("./agentApi.js", () => api);
const auth = vi.hoisted(() => ({ canEdit: true }));
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));
const data = vi.hoisted(() => ({ state: { data: null, error: null, reload: () => {} }, url: null }));
vi.mock("./useApiData.js", () => ({ default: (url) => ((data.url = url), data.state) }));
const request = vi.hoisted(() => vi.fn());
vi.mock("./TaskEditor.jsx", () => ({ request }));
const sel = vi.hoisted(() => ({ value: { projects: ["DF", "ZZ"], isSelected: (k) => k !== "ZZ" } }));
vi.mock("./useProjectSelection.jsx", () => ({ useProjectSelection: () => sel.value }));

import JiraIssuesPanel, { JIRA_PANEL_COLLAPSED_STORAGE_KEY, JiraLink, jiraProjectOf, useJiraBaseUrl } from "./JiraIssues.jsx";

const issues = [
  { key: "DF-1", url: "http://j/DF-1", status: "Open", summary: "Linked", task: { key: "T-1", stepName: "Doing" }, projectKeys: ["DF"] },
  { key: "DF-2", url: "http://j/DF-2", status: "Open", summary: "Free", projectKeys: ["DF"] },
  { key: "ZZ-1", url: "http://j/ZZ-1", status: "Open", summary: "Hidden", projectKeys: ["ZZ"] },
];
let reload;
beforeEach(() => {
  window.localStorage.clear();
  window.localStorage.setItem("aidashboard.jiraIssuesCollapsed", "false");
  auth.canEdit = true;
  reload = vi.fn();
  data.state = { data: { enabled: true, issues }, error: null, reload };
  request.mockImplementation(async (url) =>
    url === "/api/agent-tasks"
      ? [{ key: "T-2", title: "Cand", projectKey: "DF" }, { key: "T-3", title: "Done", projectKey: "DF", step: "Done" }, { key: "T-4", jiraKey: "X-1", projectKey: "DF" }]
      : { steps: [{ key: "Done", category: "Done" }] },
  );
  api.importJiraIssue.mockResolvedValue({});
  api.connectJiraIssue.mockResolvedValue({});
});
const originalMatchMedia = window.matchMedia;
function mockMatchMedia(matches) {
  const listeners = new Set();
  const mql = {
    matches,
    addEventListener: vi.fn((type, fn) => listeners.add(fn)),
    removeEventListener: vi.fn((type, fn) => listeners.delete(fn)),
  };
  window.matchMedia = vi.fn(() => mql);
  return { mql, listeners };
}
afterEach(() => {
  window.matchMedia = originalMatchMedia;
  cleanup();
  vi.clearAllMocks();
});

test("JiraLink and jiraProjectOf", () => {
  expect(jiraProjectOf("df-12")).toBe("DF");
  const { container, rerender } = render(<JiraLink baseUrl={null} jiraKey="A-1" />);
  expect(container.innerHTML).toBe("");
  rerender(<JiraLink baseUrl="http://j" jiraKey="A-1" className="x" />);
  expect(screen.getByTestId("jira-link").getAttribute("href")).toBe("http://j/browse/A-1");
  fireEvent.click(screen.getByTestId("jira-link"));
});

test("lists visible issues, collapsed by default, and toggles with storage", async () => {
  window.localStorage.clear();
  render(<JiraIssuesPanel tasksVersion={0} />);
  expect(data.url).toContain("hiddenProjects=ZZ");
  expect(screen.getByText("Jira issues (2 of 3)")).toBeTruthy();
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(true);
  fireEvent.click(screen.getByTestId("jira-issues-toggle"));
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(false);
  expect(window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY)).toBe("false");
  expect(screen.getByTestId("jira-issue-task").textContent).toContain("T-1");
  await waitFor(() => expect(screen.getByTestId("jira-connect-select")).toBeTruthy());
  expect(screen.getByTestId("jira-connect-select").querySelectorAll("option")).toHaveLength(2);
});

test("imports an issue and reports changes", async () => {
  const onChanged = vi.fn();
  render(<JiraIssuesPanel tasksVersion={2} onChanged={onChanged} />);
  expect(reload).toHaveBeenCalled();
  fireEvent.click(screen.getByTestId("jira-import-button"));
  await waitFor(() => expect(onChanged).toHaveBeenCalled());
  expect(api.importJiraIssue).toHaveBeenCalledWith("DF-2");
});

test("connects an issue to a task, shows errors", async () => {
  render(<JiraIssuesPanel tasksVersion={0} />);
  const select = await screen.findByTestId("jira-connect-select");
  expect(screen.getByTestId("jira-connect-button").disabled).toBe(true);
  fireEvent.change(select, { target: { value: "T-2" } });
  api.connectJiraIssue.mockRejectedValueOnce(new Error(""));
  fireEvent.click(screen.getByTestId("jira-connect-button"));
  expect((await screen.findByRole("alert")).textContent).toBe("Request failed");
  fireEvent.click(screen.getByTestId("jira-connect-button"));
  await waitFor(() => expect(api.connectJiraIssue).toHaveBeenLastCalledWith("DF-2", "T-2"));
});

test("read-only users get no actions; hidden when jira is off; error banner", async () => {
  auth.canEdit = false;
  const { container, rerender } = render(<JiraIssuesPanel tasksVersion={0} />);
  expect(screen.queryByTestId("jira-import-button")).toBeNull();
  data.state = { data: { enabled: false, issues: [] }, error: null, reload };
  rerender(<JiraIssuesPanel tasksVersion={0} />);
  expect(container.innerHTML).toBe("");
  data.state = { data: { enabled: true, issues }, error: "boom", reload };
  rerender(<JiraIssuesPanel tasksVersion={0} />);
  expect(screen.getByRole("alert").textContent).toContain("boom");
});

test("task lookup failure yields no candidates", async () => {
  request.mockRejectedValue(new Error("x"));
  render(<JiraIssuesPanel tasksVersion={0} />);
  await waitFor(() => expect(request).toHaveBeenCalled());
  expect(screen.queryByTestId("jira-connect-select")).toBeNull();
});

test("stored expanded state and blocked storage", () => {
  window.localStorage.clear();
  window.localStorage.setItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY, "false");
  const { unmount } = render(<JiraIssuesPanel tasksVersion={0} />);
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(false);
  unmount();
  const get = vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("b"); });
  const set = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("b"); });
  render(<JiraIssuesPanel tasksVersion={0} />);
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(true);
  fireEvent.click(screen.getByTestId("jira-issues-toggle"));
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(false);
  get.mockRestore();
  set.mockRestore();
});

test("useJiraBaseUrl loads once and resets after failure", async () => {
  request.mockReset();
  request.mockRejectedValueOnce(new Error("x"));
  const first = renderHook(() => useJiraBaseUrl());
  await act(async () => {});
  expect(first.result.current).toBeNull();
  request.mockResolvedValue({ jiraBaseUrl: "http://j" });
  const second = renderHook(() => useJiraBaseUrl());
  await waitFor(() => expect(second.result.current).toBe("http://j"));
  const third = renderHook(() => useJiraBaseUrl());
  await waitFor(() => expect(third.result.current).toBe("http://j"));
  expect(request).toHaveBeenCalledTimes(2);
});

test("DFAI-692 narrow screen locks the panel collapsed even when saved expanded", () => {
  mockMatchMedia(true);
  render(<JiraIssuesPanel tasksVersion={0} />);
  const toggle = screen.getByTestId("jira-issues-toggle");
  expect(toggle.getAttribute("aria-expanded")).toBe("false");
  expect(toggle.disabled).toBe(true);
  expect(toggle.getAttribute("title")).toBe("Expand on a wider screen");
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(true);
});

test("DFAI-692 narrow screen click does nothing and never writes storage", () => {
  mockMatchMedia(true);
  render(<JiraIssuesPanel tasksVersion={0} />);
  fireEvent.click(screen.getByTestId("jira-issues-toggle"));
  expect(screen.getByTestId("jira-issues-toggle").getAttribute("aria-expanded")).toBe("false");
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(true);
  expect(window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY)).toBe("false");
  cleanup();
  window.localStorage.clear();
  render(<JiraIssuesPanel tasksVersion={0} />);
  fireEvent.click(screen.getByTestId("jira-issues-toggle"));
  expect(window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY)).toBeNull();
});

test("DFAI-692 wide screen expands and collapses and writes storage", () => {
  mockMatchMedia(false);
  window.localStorage.clear();
  render(<JiraIssuesPanel tasksVersion={0} />);
  const toggle = screen.getByTestId("jira-issues-toggle");
  expect(toggle.disabled).toBe(false);
  fireEvent.click(toggle);
  expect(toggle.getAttribute("aria-expanded")).toBe("true");
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(false);
  expect(window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY)).toBe("false");
  fireEvent.click(toggle);
  expect(toggle.getAttribute("aria-expanded")).toBe("false");
  expect(window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY)).toBe("true");
});

test("DFAI-692 going from narrow to wide shows the saved expanded state", () => {
  const { listeners } = mockMatchMedia(true);
  render(<JiraIssuesPanel tasksVersion={0} />);
  expect(screen.getByTestId("jira-issues-toggle").getAttribute("aria-expanded")).toBe("false");
  act(() => listeners.forEach((fn) => fn({ matches: false })));
  expect(screen.getByTestId("jira-issues-toggle").getAttribute("aria-expanded")).toBe("true");
  expect(screen.getByTestId("jira-issues-body").hidden).toBe(false);
});

test("toggle is the last element of the header row, after the title (DFAI-809)", async () => {
  window.localStorage.clear();
  render(<JiraIssuesPanel tasksVersion={0} />);
  const toggle = await screen.findByTestId("jira-issues-toggle");
  const row = toggle.parentElement;
  expect(row.lastElementChild).toBe(toggle);
  const h2 = row.querySelector("h2");
  expect(h2.nextElementSibling).toBe(toggle);
});
