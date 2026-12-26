import { afterEach, expect, it, vi } from "vitest";
import { act, cleanup, renderHook } from "@testing-library/react";
import useViewSettings from "./useViewSettings.js";
import { VIEW_SETTINGS_STORAGE_KEY, defaultViewSettings } from "./viewSettings.js";

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

const stored = () => JSON.parse(window.localStorage.getItem(VIEW_SETTINGS_STORAGE_KEY));

it("starts from stored settings", () => {
  window.localStorage.setItem(VIEW_SETTINGS_STORAGE_KEY, JSON.stringify({ jira: false }));
  const { result } = renderHook(() => useViewSettings());
  expect(result.current.visibility).toEqual({ ...defaultViewSettings(), jira: false });
});

it("toggle flips a known id and stores it; unknown id is a no-op", () => {
  const { result } = renderHook(() => useViewSettings());
  act(() => result.current.toggle("agents"));
  expect(result.current.visibility.agents).toBe(false);
  expect(stored().agents).toBe(false);
  act(() => result.current.toggle("nope"));
  expect(result.current.visibility).toEqual({ ...defaultViewSettings(), agents: false });
  act(() => result.current.toggle("agents"));
  expect(result.current.visibility.agents).toBe(true);
});

it("showAll restores and stores the defaults", () => {
  const { result } = renderHook(() => useViewSettings());
  act(() => result.current.toggle("usage"));
  act(() => result.current.showAll());
  expect(result.current.visibility).toEqual(defaultViewSettings());
  expect(stored()).toEqual(defaultViewSettings());
});

it("keeps working when storage throws", () => {
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => { throw new Error("blocked"); });
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("blocked"); });
  const { result } = renderHook(() => useViewSettings());
  expect(result.current.visibility).toEqual(defaultViewSettings());
  act(() => result.current.toggle("orbs"));
  expect(result.current.visibility.orbs).toBe(false);
});
