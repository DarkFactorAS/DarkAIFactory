// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";

vi.mock("recharts", () => {
  const Box = ({ children }) => <div>{children}</div>;
  return { Bar: () => null, BarChart: Box, Cell: () => null, Legend: () => null, Pie: Box, PieChart: Box, ResponsiveContainer: Box, Tooltip: () => null, XAxis: () => null, YAxis: () => null };
});
const orbsProps = vi.hoisted(() => []);
vi.mock("./ModelOrbs.jsx", () => ({
  default: (props) => {
    orbsProps.push(props);
    return <div data-testid="orbs">{props.disabledProviders.length}</div>;
  },
}));
// jsdom has no layout, so keyboard drags cannot measure; capture the DndContext props to call its handlers directly.
const dnd = vi.hoisted(() => ({ props: null }));
vi.mock("@dnd-kit/core", async (importOriginal) => {
  const actual = await importOriginal();
  return { ...actual, DndContext: (props) => { dnd.props = props; return <actual.DndContext {...props} />; } };
});
vi.mock("./UsagePanel.jsx", async () => {
  const { default: WidgetDragHandle } = await import("./WidgetDragHandle.jsx");
  return { default: () => <div data-testid="usage"><WidgetDragHandle /></div> };
});

import App, { formatPercent, legendLabel } from "./App.jsx";

const json = (body, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

let routes;
let calls;
let authed;
const tasks = () => [
  { key: "DF-1", summary: "Parent task", status: "In Progress", statusKey: "InProgress", labels: ["aiagent-ready-to-merge"], projectKey: "DF", subtaskTotal: 1, subtaskDone: 0 },
  { key: "DF-2", summary: "Child task", status: "In Progress", statusKey: "InProgress", labels: [], projectKey: "DF", parentKey: "DF-1" },
  { key: "DF-3", summary: "Backlog task", status: "Backlog", statusKey: "Backlog", labels: [], projectKey: "DF" },
];
beforeEach(() => {
  orbsProps.length = 0;
  window.localStorage.clear();
  authed = true;
  calls = [];
  routes = {
    "/api/auth/me": () => (authed ? json({ username: "tester" }) : json({}, 401)),
    "/api/agents": () => json([{ id: 1, name: "Steve", capabilities: [{ capability: "Builder", enabled: true }], projects: [] }]),
    "/api/tasks/active-ai": () => json(tasks()),
    "/api/tasks/config": () => json({ jiraBaseUrl: "http://j" }),
    "/api/settings/card-labels": () => json({ labels: ["x"] }),
    "/api/settings/status-order": () => json({ statuses: [] }),
    "/api/settings/projects": () => json([{ id: 1, projectKey: "DF" }]),
    "/api/llm-providers/disabled": () => json(["Copilot"]),
    "/api/stats/solved-by-project": () => json([{ project: "DF", solvedCount: 3, aiCount: 2, nonAiCount: 1 }, { project: "ZZ", solvedCount: 0, aiCount: 0, nonAiCount: 0 }]),
    "/api/jira/issues": () => json({ enabled: false, issues: [] }),
    "/api/settings/team-name": () => json({ teamName: "Team" }),
    "/api/logs": () => json({ items: [], total: 0, page: 1, pageSize: 50 }),
    "/api/logs/levels": () => json([{ value: 2, name: "INFO" }]),
    "/api/flow/steps": () => json([{ key: "InProgress" }]),
  };
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url, options = {}) => {
      const path = String(url).split("?")[0];
      calls.push(`${options.method ?? "GET"} ${url}`);
      const handler = routes[path];
      return handler ? handler(options) : json([]);
    }),
  );
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

test("formatters", () => {
  expect(formatPercent(1, 0)).toBe(0);
  expect(formatPercent(1, 3)).toBe(33);
  expect(legendLabel("AI", 1, 4)).toBe("AI (1, 25%)");
});

test("renders the dashboard home with tasks, backlog panel and detail dialog", async () => {
  render(<App />);
  expect(screen.getByRole("status").textContent).toBe("Loading...");
  await screen.findByText("Parent task");
  await screen.findByTestId("backlog-panel");
  expect(screen.getByTestId("orbs").textContent).toBe("1");
  fireEvent.click(screen.getAllByTestId("ai-task-open")[0]);
  await screen.findByTestId("task-detail");
  fireEvent.keyDown(window, { key: "Escape" });
  await waitFor(() => expect(screen.queryByTestId("task-detail")).toBeNull());
});

test("empty and failing task lists", async () => {
  routes["/api/tasks/active-ai"] = () => json([]);
  const { unmount } = render(<App />);
  await screen.findByText("No active AI tasks.");
  unmount();
  routes["/api/tasks/active-ai"] = () => json({}, 500);
  routes["/api/agents"] = () => json({}, 500);
  render(<App />);
  await waitFor(() => expect(screen.getAllByRole("alert").length).toBeGreaterThan(0));
});

test("backlog heading shows with no backlog tasks, while loading and on error (DFAI-654)", async () => {
  let resolveTasks;
  const pending = new Promise((resolve) => {
    resolveTasks = resolve;
  });
  routes["/api/tasks/active-ai"] = async () => {
    await pending;
    return json([]);
  };
  const { unmount } = render(<App />);
  await screen.findByTestId("backlog-panel");
  expect(screen.getByRole("heading", { name: "Backlog" })).toBeTruthy();
  expect(screen.queryByText("No active AI tasks.")).toBeNull();
  await act(async () => {
    resolveTasks();
  });
  await screen.findByText("No active AI tasks.");
  expect(screen.getByRole("heading", { name: "Backlog" })).toBeTruthy();
  unmount();
  routes["/api/tasks/active-ai"] = () => json({}, 500);
  render(<App />);
  await screen.findByTestId("backlog-panel");
  await waitFor(() => expect(screen.getAllByRole("alert").length).toBeGreaterThan(0));
  expect(screen.getByTestId("backlog-panel")).toBeTruthy();
});

test("backlog cards appear under a single Backlog heading (DFAI-654)", async () => {
  render(<App />);
  await screen.findByText("Parent task");
  expect(screen.getAllByRole("heading", { name: "Backlog" }).length).toBe(1);
  expect(screen.getByTestId("backlog-host").children.length).toBeGreaterThan(0);
});

test("no backlog panel when no project is selected (DFAI-654)", async () => {
  render(<App />);
  await screen.findByText("Parent task");
  const toggles = await screen.findAllByTestId("project-selector-toggle");
  toggles.forEach((b) => b.getAttribute("aria-pressed") === "true" && fireEvent.click(b));
  await waitFor(() => expect(screen.queryByTestId("backlog-panel")).toBeNull());
  expect(screen.queryByTestId("backlog-host")).toBeNull();
});

test("model orbs sit at the sticky bottom of the left column below the backlog (DFAI-676)", async () => {
  render(<App />);
  await screen.findByText("Parent task");
  const backlogPanel = await screen.findByTestId("backlog-panel");
  const left = screen.getByTestId("left-column");
  const right = screen.getByTestId("right-column");
  const dock = await screen.findByTestId("model-orbs-dock");
  expect(within(left).getByTestId("orbs")).toBeTruthy();
  expect(within(left).getByTestId("model-orbs-dock")).toBe(dock);
  expect(within(right).queryByTestId("orbs")).toBeNull();
  expect(backlogPanel.compareDocumentPosition(dock) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(left.lastElementChild).toBe(dock.parentElement);
  for (const cls of ["sticky", "bottom-0", "mt-auto", "hidden", "xl:block"]) expect(dock.className).toContain(cls);
  expect(orbsProps[orbsProps.length - 1].orbSize).toBe(80);
});

test("model orbs still render when no project is selected (DFAI-676)", async () => {
  render(<App />);
  await screen.findByText("Parent task");
  const toggles = await screen.findAllByTestId("project-selector-toggle");
  toggles.forEach((b) => b.getAttribute("aria-pressed") === "true" && fireEvent.click(b));
  await waitFor(() => expect(screen.queryByTestId("backlog-panel")).toBeNull());
  expect(within(screen.getByTestId("left-column")).getByTestId("orbs")).toBeTruthy();
});

test("no model orbs or dock when the disabled providers request fails (DFAI-676)", async () => {
  let resolveDisabled;
  let disabledRequested = false;
  const pendingDisabled = new Promise((resolve) => {
    resolveDisabled = resolve;
  });
  routes["/api/llm-providers/disabled"] = async () => {
    disabledRequested = true;
    await pendingDisabled;
    return json({}, 500);
  };
  render(<App />);
  await screen.findByText("Parent task");
  await waitFor(() => expect(disabledRequested).toBe(true));
  await act(async () => {
    resolveDisabled();
    await pendingDisabled;
  });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });
  expect(screen.queryByTestId("orbs")).toBeNull();
  expect(screen.queryByTestId("model-orbs-dock")).toBeNull();
});

test("only backlog tasks shows the other-tasks hint", async () => {
  routes["/api/tasks/active-ai"] = () => json([tasks()[2]]);
  render(<App />);
  await screen.findByText("No other active AI tasks in the selected projects.");
});

test("anonymous users see the dashboard, protected pages show login, login page replaces dashboard", async () => {
  authed = false;
  render(<App />);
  await screen.findByText("Parent task");
  fireEvent.click(screen.getByRole("button", { name: "Agents" }));
  await screen.findByTestId("login-form");
  fireEvent.click(screen.getByText("Back to dashboard"));
});

test("analytics page: charts, AI label editor", async () => {
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Analytics" }));
  await screen.findByTestId("solved-project-chart");
  expect(screen.getByTestId("solved-ai-pie")).toBeTruthy();
  fireEvent.click(screen.getByLabelText("Expand AI vs non-AI details"));
  expect(screen.getByText(/DF: AI \(2, 67%\)/)).toBeTruthy();
  fireEvent.click(screen.getByLabelText("Collapse AI vs non-AI details"));
  fireEvent.click(screen.getByText("Edit AI labels"));
  await screen.findByTestId("ai-labels-editor");
  fireEvent.click(within(screen.getByTestId("ai-labels-editor")).getByText("Cancel"));
  fireEvent.click(screen.getByText("Edit AI labels"));
  routes["/api/settings/ai-labels"] = () => json({ labels: [] });
  await waitFor(() => expect(within(screen.getByTestId("ai-labels-editor")).getByText("Save").disabled).toBe(false));
  fireEvent.click(within(screen.getByTestId("ai-labels-editor")).getByText("Save"));
  await waitFor(() => expect(screen.queryByTestId("ai-labels-editor")).toBeNull());
});

test("analytics page with no solved tasks", async () => {
  routes["/api/stats/solved-by-project"] = () => json([{ project: "DF", solvedCount: 0, aiCount: 0, nonAiCount: 0 }]);
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Analytics" }));
  await screen.findAllByText("No solved tasks.");
  fireEvent.click(screen.getByLabelText("Expand AI vs non-AI details"));
  expect(screen.getAllByText("No solved tasks.").length).toBeGreaterThan(1);
});

test.each([
  ["Agents", "page-agents"],
  ["LLM models", "page-llmmodels"],
  ["Rules", "page-rules"],
  ["Flow", "page-flow"],
  ["Logs", "page-logs"],
  ["Config", "page-config"],
])("navigates to %s", async (label, testId) => {
  render(<App />);
  await screen.findByText("Parent task");
  const button = screen.queryByRole("button", { name: label }) ?? screen.getByRole("button", { name: new RegExp(label, "i") });
  fireEvent.click(button);
  await screen.findByTestId(testId);
  fireEvent.click(within(screen.getByRole("heading", { level: 1 })).getByRole("button"));
  await screen.findByTestId("left-column");
});

test("config page saves editors and bumps versions", async () => {
  routes["/api/settings/active-statuses"] = () => json({ statuses: [] });
  routes["/api/settings/ai-labels"] = () => json({ labels: [] });
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Config" }));
  const section = await screen.findByTestId("config-section-active-statuses");
  const toggle = within(section).queryByRole("button", { expanded: false });
  if (toggle) fireEvent.click(toggle);
  await waitFor(() => expect(calls).toContain("GET /api/settings/active-statuses"));
  await waitFor(() => expect(within(section).getByText("Save").disabled).toBe(false));
  fireEvent.click(within(section).getByText("Save"));
  await waitFor(() => expect(calls.some((c) => c.startsWith("PUT /api/settings/active-statuses") || c.startsWith("POST /api/settings/active-statuses"))).toBe(true));
  fireEvent.click(within(screen.getByTestId("config-section-card-labels")).getByText("Save"));
  fireEvent.click(within(screen.getByTestId("config-section-ai-labels")).getByText("Cancel"));
  await screen.findByTestId("left-column");
});

test("logging out of the config page returns home", async () => {
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Config" }));
  await screen.findByTestId("page-config");
  routes["/api/auth/logout"] = () => json({});
  fireEvent.click(screen.getByTestId("account-button"));
  fireEvent.click(await screen.findByText(/log ?out|sign out/i));
  await screen.findByTestId("left-column");
});

test("agent polling keeps the clock moving and recovers after errors", async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  render(<App />);
  await screen.findByText("Parent task");
  routes["/api/agents"] = () => json({}, 500);
  await act(async () => {
    vi.advanceTimersByTime(31000);
  });
  routes["/api/agents"] = () => json([]);
  await act(async () => {
    vi.advanceTimersByTime(31000);
  });
  expect(calls.filter((c) => c === "GET /api/agents").length).toBeGreaterThan(2);
});

const enableJira = () => {
  routes["/api/jira/issues"] = () => json({ enabled: true, issues: [{ key: "DF-100", summary: "Open issue", status: "To Do", url: "http://j/browse/DF-100" }] });
};

test("Jira issues panel is in the left column, not the right (DFAI-686)", async () => {
  enableJira();
  render(<App />);
  await screen.findByText("Parent task");
  const panel = await screen.findByTestId("jira-issues-panel");
  expect(within(screen.getByTestId("left-column")).getByTestId("jira-issues-panel")).toBe(panel);
  expect(within(screen.getByTestId("right-column")).queryByTestId("jira-issues-panel")).toBeNull();
});

test("Jira issues panel sits between the backlog and the model orbs dock (DFAI-686)", async () => {
  enableJira();
  render(<App />);
  await screen.findByText("Parent task");
  const backlog = await screen.findByTestId("backlog-panel");
  const dock = await screen.findByTestId("model-orbs-dock");
  const panel = screen.getByTestId("jira-issues-panel");
  expect(backlog.compareDocumentPosition(panel) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(panel.compareDocumentPosition(dock) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

test("Jira issues panel is hidden in the left column once no project is selected (DFAI-686)", async () => {
  enableJira();
  render(<App />);
  await screen.findByText("Parent task");
  await screen.findByTestId("jira-issues-panel");
  const toggles = await screen.findAllByTestId("project-selector-toggle");
  toggles.forEach((b) => b.getAttribute("aria-pressed") === "true" && fireEvent.click(b));
  await waitFor(() => expect(screen.queryByTestId("backlog-panel")).toBeNull());
  await waitFor(() => expect(screen.queryByTestId("jira-issues-panel")).toBeNull());
  expect(within(screen.getByTestId("left-column")).queryByTestId("jira-issues-panel")).toBeNull();
});

// DFAI-784: view settings wiring.
const MAIN_BOTH = "xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]";
const ALL_TOGGLES = ["filters", "agents", "backlog", "templates", "jira", "orbs", "usage", "completed", "projectLinks"];
const toggleView = (id) => fireEvent.click(screen.getByTestId(`view-toggle-${id}`));
const mainEl = () => screen.getByTestId("middle-column").parentElement;
const seedViewData = () => {
  enableJira();
  routes["/api/task-templates"] = () => json([{ id: 1, name: "Bug", description: "Fix it", mode: "task" }]);
  routes["/api/settings/projects"] = () => json([{ id: 1, projectKey: "DF", websiteUrl: "https://df.example.com" }]);
};
const renderDashboard = async () => {
  seedViewData();
  const result = render(<App />);
  await screen.findByText("Parent task");
  await screen.findByTestId("backlog-panel");
  return result;
};

test("view settings bar shows on the dashboard only (DFAI-784)", async () => {
  await renderDashboard();
  const bar = screen.getByTestId("view-settings-bar");
  expect(ALL_TOGGLES.every((id) => within(bar).getByTestId(`view-toggle-${id}`))).toBe(true);
  expect(within(bar).getAllByRole("button").filter((b) => b.dataset.testid?.startsWith("view-toggle-")).length).toBe(9);
  expect(mainEl().className).toContain(MAIN_BOTH);
  fireEvent.click(screen.getByRole("button", { name: "Logs" }));
  await screen.findByTestId("page-logs");
  expect(screen.queryByTestId("view-settings-bar")).toBeNull();
});

test("hiding Backlog removes the panel and cards and persists (DFAI-784)", async () => {
  const { unmount } = await renderDashboard();
  await waitFor(() => expect(screen.getByTestId("backlog-host").children.length).toBeGreaterThan(0));
  toggleView("backlog");
  await waitFor(() => expect(screen.queryByTestId("backlog-panel")).toBeNull());
  expect(screen.queryByText("Backlog task")).toBeNull();
  expect(within(screen.getByTestId("middle-column")).queryByText("Backlog task")).toBeNull();
  expect(screen.getByText("Parent task")).toBeTruthy();
  unmount();
  render(<App />);
  await screen.findByText("Parent task");
  expect(screen.queryByTestId("backlog-panel")).toBeNull();
});

test("Templates show alone without the Backlog heading (DFAI-784)", async () => {
  await renderDashboard();
  await screen.findByTestId("backlog-template-bar");
  toggleView("backlog");
  const panel = await screen.findByTestId("templates-panel");
  expect(within(panel).getByTestId("backlog-template-bar")).toBeTruthy();
  expect(screen.queryByRole("heading", { name: "Backlog" })).toBeNull();
  expect(screen.queryByTestId("backlog-host")).toBeNull();
  toggleView("templates");
  await waitFor(() => expect(screen.queryByTestId("backlog-template-bar")).toBeNull());
  expect(screen.queryByTestId("templates-panel")).toBeNull();
});

test.each([
  ["jira", "jira-issues-panel"],
  ["filters", "filters-section"],
  ["agents", "agent-slots"],
  ["usage", "usage"],
  ["completed", "completed-tasks"],
  ["projectLinks", "project-links"],
])("hiding %s removes %s (DFAI-784)", async (id, testId) => {
  await renderDashboard();
  await screen.findByTestId(testId);
  toggleView(id);
  await waitFor(() => expect(screen.queryByTestId(testId)).toBeNull());
});

test("hiding every right section removes the right column (DFAI-784)", async () => {
  await renderDashboard();
  ["usage", "completed", "projectLinks"].forEach(toggleView);
  expect(screen.queryByTestId("right-column")).toBeNull();
  expect(mainEl().className).toContain("xl:grid-cols-[minmax(20rem,1fr)_2fr]");
});

test("hiding every left section removes the left column (DFAI-784)", async () => {
  await renderDashboard();
  ["filters", "agents", "backlog", "templates", "jira", "orbs"].forEach(toggleView);
  expect(screen.queryByTestId("left-column")).toBeNull();
  expect(mainEl().className).toContain("xl:grid-cols-[2fr_minmax(20rem,1fr)]");
});

test("hiding everything keeps the middle column and Show all restores (DFAI-784)", async () => {
  await renderDashboard();
  ALL_TOGGLES.forEach(toggleView);
  expect(screen.queryByTestId("left-column")).toBeNull();
  expect(screen.queryByTestId("right-column")).toBeNull();
  expect(screen.getByTestId("middle-column")).toBeTruthy();
  expect(screen.getByTestId("new-task-bar")).toBeTruthy();
  expect(mainEl().className).toContain("xl:grid-cols-1");
  fireEvent.click(screen.getByTestId("view-show-all"));
  await screen.findByTestId("backlog-panel");
  for (const id of ["left-column", "right-column", "filters-section", "agent-slots", "backlog-template-bar", "jira-issues-panel", "model-orbs-dock", "usage", "completed-tasks", "project-links"]) {
    expect(await screen.findByTestId(id)).toBeTruthy();
  }
  expect(mainEl().className).toContain(MAIN_BOTH);
});

test("invalid stored view settings show every section (DFAI-784)", async () => {
  window.localStorage.setItem("aidashboard.viewSettings", "{not json");
  await renderDashboard();
  expect(screen.getByTestId("left-column")).toBeTruthy();
  expect(screen.getByTestId("right-column")).toBeTruthy();
  expect(mainEl().className).toContain(MAIN_BOTH);
});

test("menu item hides and shows the whole view settings bar and persists (DFAI-787)", async () => {
  const { unmount } = await renderDashboard();
  expect(screen.getByTestId("view-settings-bar")).toBeTruthy();
  fireEvent.click(screen.getByTestId("view-settings-menu-toggle"));
  expect(screen.queryByTestId("view-settings-bar")).toBeNull();
  unmount();
  await renderDashboard();
  expect(screen.queryByTestId("view-settings-bar")).toBeNull();
  fireEvent.click(screen.getByTestId("view-settings-menu-toggle"));
  expect(screen.getByTestId("view-settings-bar")).toBeTruthy();
});

// DFAI-793: columns render from the widget layout.
const LAYOUT_KEY = "aidashboard.widgetLayout";

test("a stored layout moves Jira to the right column (DFAI-793)", async () => {
  window.localStorage.setItem(LAYOUT_KEY, JSON.stringify({
    left: ["filters", "agents", "backlog", "orbs"],
    right: ["usage", "jira", "completed", "projectLinks"],
  }));
  await renderDashboard();
  const jira = await screen.findByTestId("widget-jira");
  expect(within(screen.getByTestId("right-column")).getByTestId("widget-jira")).toBe(jira);
  expect(within(screen.getByTestId("left-column")).queryByTestId("widget-jira")).toBeNull();
  expect(jira.getAttribute("data-widget-id")).toBe("jira");
});

test("the default layout keeps the existing DOM order (DFAI-793)", async () => {
  await renderDashboard();
  const ids = (col) => Array.from(screen.getByTestId(col).children).map((el) => el.getAttribute("data-widget-id"));
  expect(ids("left-column")).toEqual(["filters", "agents", "backlog", "jira", "orbs"]);
  expect(ids("right-column")).toEqual(["usage", "completed", "projectLinks"]);
  expect(screen.getByTestId("right-column").className).toContain("flex-col");
});

test("hiding every widget in the left column removes it (DFAI-793)", async () => {
  await renderDashboard();
  ["filters", "agents", "backlog", "templates", "jira", "orbs"].forEach(toggleView);
  expect(screen.queryByTestId("left-column")).toBeNull();
});

test("the orbs dock only gets mt-auto when last in its column (DFAI-793)", async () => {
  window.localStorage.setItem(LAYOUT_KEY, JSON.stringify({
    left: ["filters", "agents", "backlog", "orbs", "jira"],
    right: ["usage", "completed", "projectLinks"],
  }));
  await renderDashboard();
  const dock = await screen.findByTestId("model-orbs-dock");
  expect(dock.className).not.toContain("mt-auto");
  expect(dock.className).not.toContain("sticky");
  expect(dock.className).toContain("xl:block");
  cleanup();
  window.localStorage.setItem(LAYOUT_KEY, JSON.stringify({
    left: ["filters", "agents", "backlog", "jira"],
    right: ["usage", "completed", "projectLinks", "orbs"],
  }));
  await renderDashboard();
  const lastDock = await screen.findByTestId("model-orbs-dock");
  expect(within(screen.getByTestId("right-column")).getByTestId("model-orbs-dock")).toBe(lastDock);
  expect(lastDock.className).toContain("mt-auto");
});

// DFAI-794: drag and drop of the left and right column widgets.
const stored = () => JSON.parse(window.localStorage.getItem(LAYOUT_KEY));

test("every visible side widget has a drag handle and the middle column has none (DFAI-794)", async () => {
  await renderDashboard();
  await screen.findByTestId("widget-jira");
  for (const [id, label] of [["filters", "Filters"], ["agents", "Agents"], ["usage", "AI usage"], ["completed", "Completed tasks"], ["projectLinks", "Project websites"]]) {
    const handle = await screen.findByTestId(`widget-drag-${id}`);
    expect(handle.getAttribute("aria-label")).toBe(`Move ${label}`);
    expect(handle.getAttribute("title")).toBe(`Move ${label}`);
  }
  expect(within(screen.getByTestId("middle-column")).queryByRole("button", { name: /^Move / })).toBeNull();
});

test("the keyboard sensor picks up a widget from its handle (DFAI-794)", async () => {
  await renderDashboard();
  const handle = await screen.findByTestId("widget-drag-usage");
  expect(handle.getAttribute("aria-roledescription")).toBe("sortable");
  expect(handle.getAttribute("tabindex")).toBe("0");
});

test("the usage drag handle sits inside the usage widget, not inside a toggle button (DFAI-810)", async () => {
  await renderDashboard();
  const handle = await screen.findByTestId("widget-drag-usage");
  expect(screen.getByTestId("widget-usage").contains(handle)).toBe(true);
  expect(handle.parentElement.closest("button")).toBeNull();
});

test("dropping a widget on another widget reorders its column and saves (DFAI-794)", async () => {
  await renderDashboard();
  await screen.findByTestId("widget-drag-usage");
  act(() => dnd.props.onDragEnd({ active: { id: "usage" }, over: { id: "projectLinks", data: { current: { sortable: { containerId: "right" } } } } }));
  expect(stored()).toEqual({ left: ["filters", "agents", "backlog", "jira", "orbs"], right: ["completed", "projectLinks", "usage"] });
});

test("dropping a left widget on column-right moves it and saves (DFAI-794)", async () => {
  await renderDashboard();
  await screen.findByTestId("widget-drag-jira");
  act(() => dnd.props.onDragEnd({ active: { id: "jira" }, over: { id: "column-right", data: { current: {} } } }));
  expect(stored().left).not.toContain("jira");
  expect(stored().right).toEqual(["usage", "completed", "projectLinks", "jira"]);
  expect(within(screen.getByTestId("right-column")).getByTestId("widget-jira")).toBeTruthy();
});

test("a drag that ends outside any target changes nothing (DFAI-794)", async () => {
  await renderDashboard();
  await screen.findByTestId("widget-drag-usage");
  act(() => dnd.props.onDragEnd({ active: { id: "usage" }, over: null }));
  expect(window.localStorage.getItem(LAYOUT_KEY)).toBeNull();
});

test("clicking a button inside a widget does not start a drag (DFAI-794)", async () => {
  await renderDashboard();
  await screen.findByTestId("widget-drag-filters");
  const button = within(screen.getByTestId("widget-filters")).getAllByRole("button").find((b) => !b.getAttribute("data-testid")?.startsWith("widget-drag-"));
  fireEvent.pointerDown(button, { button: 0, isPrimary: true });
  fireEvent.pointerUp(button);
  fireEvent.click(button);
  expect(window.localStorage.getItem(LAYOUT_KEY)).toBeNull();
});

test("Reset layout restores default positions and keeps visibility (DFAI-795)", async () => {
  window.localStorage.setItem(LAYOUT_KEY, JSON.stringify({
    left: ["filters", "agents", "backlog", "orbs"],
    right: ["usage", "jira", "completed", "projectLinks"],
  }));
  const viewSettings = JSON.stringify({ usage: false });
  window.localStorage.setItem("aidashboard.viewSettings", viewSettings);
  await renderDashboard();
  const jira = await screen.findByTestId("widget-jira");
  expect(within(screen.getByTestId("right-column")).getByTestId("widget-jira")).toBe(jira);
  expect(screen.queryByTestId("widget-layout-reset")).toBeNull();
  fireEvent.click(await screen.findByRole("button", { name: "Config" }));
  const section = await screen.findByTestId("config-section-layout");
  fireEvent.click(within(section).getByTestId("widget-layout-reset"));
  expect(within(section).getByText("Layout reset")).toBeTruthy();
  fireEvent.click(within(screen.getByRole("heading", { level: 1 })).getByRole("button"));
  await screen.findByTestId("left-column");
  const ids = (col) => Array.from(screen.getByTestId(col).children).map((el) => el.getAttribute("data-widget-id"));
  expect(within(screen.getByTestId("left-column")).getByTestId("widget-jira")).toBeTruthy();
  expect(ids("left-column")).toEqual(["filters", "agents", "backlog", "jira", "orbs"]);
  expect(window.localStorage.getItem(LAYOUT_KEY)).toBeNull();
  expect(window.localStorage.getItem("aidashboard.viewSettings")).toBe(viewSettings);
  expect(screen.queryByTestId("usage")).toBeNull();
});

test("drag handles precede the title and are not inside the toggle (DFAI-809)", async () => {
  await renderDashboard();
  for (const [id, toggleId] of [["filters", "filters-toggle"], ["jira", "jira-issues-toggle"]]) {
    const handle = await screen.findByTestId(`widget-drag-${id}`);
    const widget = screen.getByTestId(`widget-${id}`);
    const toggle = within(widget).getByTestId(toggleId);
    expect(widget.contains(handle)).toBe(true);
    expect(toggle.contains(handle)).toBe(false);
    const title = widget.querySelector("h2");
    const row = id === "jira" ? title.parentElement : title;
    expect(handle.compareDocumentPosition(id === "jira" ? title : toggle) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(row).toBeTruthy();
  }
});

test("inline drag handles precede the heading in widgets without a toggle (DFAI-808)", async () => {
  await renderDashboard();
  await screen.findByTestId("project-links");
  const cases = [
    ["agent-slots", "agents", "Agents"],
    ["completed-tasks", "completed", /^Completed tasks/],
    ["project-links", "projectLinks", "Project websites"],
    ["backlog-panel", "backlog", "Backlog"],
  ];
  for (const [section, id, title] of cases) {
    const scope = within(screen.getByTestId(section));
    const handle = scope.getByTestId(`widget-drag-${id}`);
    const heading = scope.getByRole("heading", { level: 2, name: title });
    expect(handle.compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  }
  expect(within(screen.getByTestId("model-orbs-dock")).getByTestId("widget-drag-orbs")).toBeTruthy();
});
