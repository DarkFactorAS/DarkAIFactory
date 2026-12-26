import { afterEach, expect, it, vi } from "vitest";
import {
  WIDGET_LAYOUT_STORAGE_KEY, defaultLayout, loadLayout, moveWidget, normalizeLayout, resetLayout, saveLayout,
} from "./widgetLayout.js";

afterEach(() => {
  vi.restoreAllMocks();
  window.localStorage.clear();
});

it("returns the default layout when the key is missing", () => {
  expect(loadLayout()).toEqual(defaultLayout());
  expect(defaultLayout()).toEqual({
    left: ["filters", "agents", "backlog", "jira", "orbs"],
    right: ["usage", "completed", "projectLinks"],
  });
});

it("round-trips a saved layout", () => {
  const l = { left: ["agents", "filters", "backlog", "jira"], right: ["orbs", "usage", "completed", "projectLinks"] };
  saveLayout(l);
  expect(loadLayout()).toEqual(l);
});

it("falls back to default on corrupt JSON", () => {
  window.localStorage.setItem(WIDGET_LAYOUT_STORAGE_KEY, "{nope");
  expect(loadLayout()).toEqual(defaultLayout());
});

it("survives storage that throws", () => {
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("blocked"); });
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("blocked"); });
  vi.spyOn(Storage.prototype, "removeItem").mockImplementation(() => { throw new Error("blocked"); });
  expect(loadLayout()).toEqual(defaultLayout());
  expect(() => saveLayout(defaultLayout())).not.toThrow();
  expect(resetLayout()).toEqual(defaultLayout());
});

it("removes unknown ids", () => {
  const l = normalizeLayout({ left: ["bogus", ...defaultLayout().left], right: [5, ...defaultLayout().right] });
  expect(l).toEqual(defaultLayout());
});

it("removes duplicates, left wins over right", () => {
  const l = normalizeLayout({ left: ["agents", "agents", "filters", "backlog", "jira", "orbs"], right: ["agents", "usage", "completed", "projectLinks"] });
  expect(l.left).toEqual(["agents", "filters", "backlog", "jira", "orbs"]);
  expect(l.right).toEqual(["usage", "completed", "projectLinks"]);
});

it("appends a missing id to its default column", () => {
  const l = normalizeLayout({ left: ["agents", "filters", "backlog", "jira"], right: ["usage", "projectLinks"] });
  expect(l.left).toEqual(["agents", "filters", "backlog", "jira", "orbs"]);
  expect(l.right).toEqual(["usage", "projectLinks", "completed"]);
});

it("gives the default for non-object input", () => {
  for (const bad of [null, [], "x", 5, undefined]) expect(normalizeLayout(bad)).toEqual(defaultLayout());
});

it("moveWidget reorders within a column", () => {
  const l = moveWidget(defaultLayout(), "orbs", "agents", "left");
  expect(l.left).toEqual(["filters", "orbs", "agents", "backlog", "jira"]);
  const m = moveWidget(defaultLayout(), "filters", "backlog", "left");
  expect(m.left).toEqual(["agents", "backlog", "filters", "jira", "orbs"]);
});

it("moveWidget moves left to right", () => {
  const l = moveWidget(defaultLayout(), "agents", "completed", "right");
  expect(l.left).toEqual(["filters", "backlog", "jira", "orbs"]);
  expect(l.right).toEqual(["usage", "agents", "completed", "projectLinks"]);
});

it("moveWidget moves right to left", () => {
  const l = moveWidget(defaultLayout(), "usage", "jira", "left");
  expect(l.left).toEqual(["filters", "agents", "backlog", "usage", "jira", "orbs"]);
  expect(l.right).toEqual(["completed", "projectLinks"]);
});

it("moveWidget drops on a column container at the end", () => {
  const l = moveWidget(defaultLayout(), "filters", "right", "right");
  expect(l.right).toEqual(["usage", "completed", "projectLinks", "filters"]);
  const empty = { left: [], right: [...defaultLayout().left, ...defaultLayout().right] };
  // normalize refills a missing column, so moving the last item out keeps a valid layout
  expect(moveWidget(empty, "usage", null, "left").left).toContain("usage");
});

it("resetLayout removes only its own key", () => {
  window.localStorage.setItem("aidashboard.viewSettings", '{"agents":false}');
  saveLayout({ left: ["agents"], right: [] });
  expect(resetLayout()).toEqual(defaultLayout());
  expect(window.localStorage.getItem(WIDGET_LAYOUT_STORAGE_KEY)).toBeNull();
  expect(window.localStorage.getItem("aidashboard.viewSettings")).toBe('{"agents":false}');
});
