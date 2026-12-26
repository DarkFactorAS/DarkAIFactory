import { afterEach, expect, it, vi } from "vitest";
import {
  LEFT_SECTIONS, VIEW_SECTIONS, VIEW_SETTINGS_STORAGE_KEY, defaultViewSettings, gridColumnsFor, hasVisibleLeft,
  hasVisibleRight, normalizeViewSettings, readStoredViewSettings, storeViewSettings,
} from "./viewSettings.js";
import { DEFAULT_LAYOUT } from "./widgetLayout.js";

afterEach(() => {
  vi.restoreAllMocks();
  window.localStorage.clear();
});

const only = (ids) => ({ ...Object.fromEntries(VIEW_SECTIONS.map((s) => [s.id, false])), ...Object.fromEntries(ids.map((i) => [i, true])) });

it("defaults every id to visible", () => {
  expect(Object.keys(defaultViewSettings())).toEqual(VIEW_SECTIONS.map((s) => s.id));
  expect(Object.values(defaultViewSettings()).every((v) => v === true)).toBe(true);
  expect(readStoredViewSettings()).toEqual(defaultViewSettings());
});

it("round-trips stored values", () => {
  const v = { ...defaultViewSettings(), agents: false, usage: false };
  storeViewSettings(v);
  expect(readStoredViewSettings()).toEqual(v);
});

it("falls back to defaults on corrupt JSON", () => {
  window.localStorage.setItem(VIEW_SETTINGS_STORAGE_KEY, "{nope");
  expect(readStoredViewSettings()).toEqual(defaultViewSettings());
});

it("drops unknown keys and falls back per key for non-booleans", () => {
  expect(normalizeViewSettings({ agents: false, jira: "no", bogus: false })).toEqual({ ...defaultViewSettings(), agents: false });
  for (const bad of [null, [], "x", 5, undefined]) expect(normalizeViewSettings(bad)).toEqual(defaultViewSettings());
});

it("picks the grid class for all four cases", () => {
  expect(gridColumnsFor(defaultViewSettings())).toBe("xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]");
  expect(gridColumnsFor(only(["usage"]))).toBe("xl:grid-cols-[2fr_minmax(20rem,1fr)]");
  expect(gridColumnsFor(only(["agents"]))).toBe("xl:grid-cols-[minmax(20rem,1fr)_2fr]");
  expect(gridColumnsFor(only([]))).toBe("xl:grid-cols-1");
  expect(hasVisibleLeft(only(["orbs"]))).toBe(true);
  expect(hasVisibleRight(only(["orbs"]))).toBe(false);
  expect(hasVisibleRight(only(["projectLinks"]))).toBe(true);
});

it("does not crash when storage throws", () => {
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("blocked"); });
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("blocked"); });
  expect(readStoredViewSettings()).toEqual(defaultViewSettings());
  expect(() => storeViewSettings(defaultViewSettings())).not.toThrow();
});

const allIds = ["filters", "agents", "backlog", "jira", "orbs", "usage", "completed", "projectLinks"];

it("hides a column when all its layout ids are hidden", () => {
  const layout = { left: ["filters", "agents"], right: ["usage", "orbs"] };
  expect(hasVisibleLeft(only(["usage"]), layout)).toBe(false);
  expect(hasVisibleRight(only(["filters"]), layout)).toBe(false);
});

it("counts a moved widget in its new column", () => {
  const layout = { left: ["filters"], right: ["usage", "completed", "projectLinks", "jira"] };
  expect(hasVisibleRight(only(["jira"]), layout)).toBe(true);
  expect(hasVisibleLeft(only(["jira"]), layout)).toBe(false);
  expect(gridColumnsFor(only(["jira"]), layout)).toBe("xl:grid-cols-[2fr_minmax(20rem,1fr)]");
});

it("treats backlog as visible when only templates is on", () => {
  expect(hasVisibleLeft(only(["templates"]))).toBe(true);
  expect(hasVisibleLeft(only([]))).toBe(false);
});

it("gridColumnsFor handles every combination with a layout", () => {
  const layout = { left: ["filters", "agents", "backlog"], right: ["jira", "usage"] };
  expect(gridColumnsFor(only(allIds), layout)).toBe("xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]");
  expect(gridColumnsFor(only(["jira"]), layout)).toBe("xl:grid-cols-[2fr_minmax(20rem,1fr)]");
  expect(gridColumnsFor(only(["backlog"]), layout)).toBe("xl:grid-cols-[minmax(20rem,1fr)_2fr]");
  expect(gridColumnsFor(only(["completed"]), layout)).toBe("xl:grid-cols-1");
});

it("matches the old behaviour without a layout", () => {
  expect(gridColumnsFor(defaultViewSettings())).toBe(gridColumnsFor(defaultViewSettings(), DEFAULT_LAYOUT));
  expect(LEFT_SECTIONS).toContain("templates");
  expect(hasVisibleRight(only(["completed"]))).toBe(true);
});
