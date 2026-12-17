// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, renderHook } from "@testing-library/react";
import useTheme, { THEME_STORAGE_KEY, resolveTheme } from "./useTheme.js";

let listeners;
let dark;
beforeEach(() => {
  listeners = [];
  dark = false;
  window.localStorage.clear();
  window.matchMedia = vi.fn(() => ({
    get matches() {
      return dark;
    },
    addEventListener: (_e, fn) => listeners.push(fn),
    removeEventListener: (_e, fn) => (listeners = listeners.filter((l) => l !== fn)),
  }));
});
afterEach(() => {
  cleanup();
  document.documentElement.classList.remove("dark");
});

test("resolveTheme", () => {
  expect(resolveTheme("system", true)).toBe("dark");
  expect(resolveTheme("system", false)).toBe("light");
  expect(resolveTheme("light", true)).toBe("light");
});

test("reads stored theme, persists changes and toggles html class", () => {
  window.localStorage.setItem(THEME_STORAGE_KEY, "dark");
  const { result } = renderHook(() => useTheme());
  expect(result.current.theme).toBe("dark");
  expect(document.documentElement.classList.contains("dark")).toBe(true);
  act(() => result.current.setTheme("light"));
  expect(window.localStorage.getItem(THEME_STORAGE_KEY)).toBe("light");
  expect(document.documentElement.classList.contains("dark")).toBe(false);
  act(() => result.current.setTheme("bogus"));
  expect(result.current.theme).toBe("light");
});

test("follows system preference changes", () => {
  const { result } = renderHook(() => useTheme());
  expect(result.current.resolvedTheme).toBe("light");
  act(() => listeners.forEach((l) => l({ matches: true })));
  expect(result.current.resolvedTheme).toBe("dark");
});

test("survives blocked storage and missing matchMedia", () => {
  const getSpy = vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
    throw new Error("blocked");
  });
  const setSpy = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
    throw new Error("blocked");
  });
  window.matchMedia = undefined;
  const { result } = renderHook(() => useTheme());
  expect(result.current.theme).toBe("system");
  act(() => result.current.setTheme("dark"));
  expect(result.current.theme).toBe("dark");
  getSpy.mockRestore();
  setSpy.mockRestore();
});
