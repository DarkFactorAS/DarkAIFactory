import { afterEach, describe, expect, it, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";
import useIsNarrow from "./useIsNarrow.js";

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

describe("useIsNarrow", () => {
  const original = window.matchMedia;
  afterEach(() => {
    window.matchMedia = original;
  });

  it("uses the 1279px query and reads the initial value", () => {
    mockMatchMedia(true);
    const { result } = renderHook(() => useIsNarrow());
    expect(window.matchMedia).toHaveBeenCalledWith("(max-width: 1279px)");
    expect(result.current).toBe(true);
  });

  it("is false for wide viewports", () => {
    mockMatchMedia(false);
    const { result } = renderHook(() => useIsNarrow());
    expect(result.current).toBe(false);
  });

  it("reacts to change events", () => {
    const { listeners } = mockMatchMedia(false);
    const { result } = renderHook(() => useIsNarrow());
    act(() => listeners.forEach((fn) => fn({ matches: true })));
    expect(result.current).toBe(true);
    act(() => listeners.forEach((fn) => fn({ matches: false })));
    expect(result.current).toBe(false);
  });

  it("removes the listener on unmount", () => {
    const { mql, listeners } = mockMatchMedia(false);
    const { unmount } = renderHook(() => useIsNarrow());
    expect(listeners.size).toBe(1);
    unmount();
    expect(mql.removeEventListener).toHaveBeenCalledWith("change", expect.any(Function));
    expect(listeners.size).toBe(0);
  });

  it("returns false when matchMedia is unavailable", () => {
    window.matchMedia = undefined;
    const { result } = renderHook(() => useIsNarrow());
    expect(result.current).toBe(false);
  });
});
