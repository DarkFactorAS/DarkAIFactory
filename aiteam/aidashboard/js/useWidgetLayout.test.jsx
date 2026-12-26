import { act, renderHook } from "@testing-library/react";
import { afterEach, expect, it } from "vitest";
import useWidgetLayout from "./useWidgetLayout.js";
import { WIDGET_LAYOUT_STORAGE_KEY, defaultLayout } from "./widgetLayout.js";

afterEach(() => window.localStorage.clear());

it("setLayout persists and reset restores the default", () => {
  const { result } = renderHook(() => useWidgetLayout());
  expect(result.current.layout).toEqual(defaultLayout());
  const next = { left: ["agents", "filters", "backlog", "jira", "orbs"], right: ["usage", "completed", "projectLinks"] };
  act(() => result.current.setLayout(next));
  expect(result.current.layout).toEqual(next);
  expect(JSON.parse(window.localStorage.getItem(WIDGET_LAYOUT_STORAGE_KEY))).toEqual(next);
  act(() => result.current.reset());
  expect(result.current.layout).toEqual(defaultLayout());
  expect(window.localStorage.getItem(WIDGET_LAYOUT_STORAGE_KEY)).toBeNull();
});
