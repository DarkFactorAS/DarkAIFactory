import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";
import useViewSettingsBarVisible, { VIEW_SETTINGS_BAR_STORAGE_KEY } from "./useViewSettingsBarVisible.js";

beforeEach(() => window.localStorage.clear());
afterEach(() => vi.restoreAllMocks());

it("defaults to visible", () => {
  expect(renderHook(() => useViewSettingsBarVisible()).result.current.visible).toBe(true);
});

it("toggles and persists", () => {
  const { result, unmount } = renderHook(() => useViewSettingsBarVisible());
  act(() => result.current.toggle());
  expect(result.current.visible).toBe(false);
  expect(window.localStorage.getItem(VIEW_SETTINGS_BAR_STORAGE_KEY)).toBe("false");
  unmount();
  const again = renderHook(() => useViewSettingsBarVisible());
  expect(again.result.current.visible).toBe(false);
  act(() => again.result.current.toggle());
  expect(again.result.current.visible).toBe(true);
});

it("treats invalid values as visible", () => {
  window.localStorage.setItem(VIEW_SETTINGS_BAR_STORAGE_KEY, "garbage");
  expect(renderHook(() => useViewSettingsBarVisible()).result.current.visible).toBe(true);
});

it("survives storage errors", () => {
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
    throw new Error("blocked");
  });
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
    throw new Error("blocked");
  });
  const { result } = renderHook(() => useViewSettingsBarVisible());
  expect(result.current.visible).toBe(true);
  act(() => result.current.toggle());
  expect(result.current.visible).toBe(false);
});
