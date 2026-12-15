import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";

let mockData = [];
vi.mock("./useApiData.js", () => ({
  default: () => ({ data: mockData, loading: false, error: null }),
}));

import UsagePanel from "./UsagePanel.jsx";

const NOW = Date.parse("2026-01-01T12:00:00Z");

beforeEach(() => {
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

const fiveHour = (over = {}) => ({
  window: "five_hour",
  percent: 50,
  basis: "measured",
  windowStart: "2026-01-01T10:00:00Z",
  resetsAt: "2026-01-01T15:00:00Z",
  ...over,
});

// Renders the panel with one Claude meter and makes sure the panel body is expanded.
function renderMeter(meter) {
  mockData = [{ provider: "Claude", meters: [meter] }];
  render(<UsagePanel />);
  const toggle = screen.getByRole("button", { name: /usage/i });
  if (toggle.getAttribute("aria-expanded") !== "true") fireEvent.click(toggle);
  return screen.getByTestId("usage-meter-five_hour");
}

const barClass = (row) => within(row).getByRole("meter").firstElementChild.className;

it("renders the even-pace marker for a five_hour meter at the elapsed share of the window", () => {
  const row = renderMeter(fiveHour());
  const marker = within(row).getByTestId("usage-pace-marker");
  // 2 h of 5 h gone = 40 %
  expect(marker.style.left).toBe("calc(40% - 1px)");
  expect(marker.getAttribute("title")).toBe("Even pace: 40 % of the window gone");
});

it("shows no projection text for a five_hour meter", () => {
  const row = renderMeter(fiveHour());
  expect(within(row).queryByTestId("usage-pace")).toBeNull();
});

it("renders no marker for a five_hour meter without windowStart", () => {
  const row = renderMeter(fiveHour({ windowStart: null }));
  expect(within(row).queryByTestId("usage-pace-marker")).toBeNull();
});

it("renders no marker when percent is null", () => {
  const row = renderMeter(fiveHour({ percent: null }));
  expect(within(row).queryByTestId("usage-pace-marker")).toBeNull();
});

it("renders no marker when basis is none", () => {
  const row = renderMeter(fiveHour({ basis: "none", percent: null }));
  expect(within(row).queryByTestId("usage-pace-marker")).toBeNull();
});

it.each([
  [50, "bg-emerald-500"],
  [79, "bg-emerald-500"],
  [80, "bg-amber-500"],
  [90, "bg-amber-500"],
  [91, "bg-red-500"],
])("colours the five_hour bar at %s %% with %s regardless of pace", (percent, cls) => {
  // Elapsed is 40 %, so a pace-based colour would be warn for 50 % and above; fixed thresholds keep 50 % green.
  const row = renderMeter(fiveHour({ percent }));
  expect(barClass(row)).toContain(cls);
});

it("renders nothing when no provider is returned", () => {
  mockData = [];
  render(<UsagePanel />);
  expect(screen.queryByTestId("usage-panel")).toBeNull();
});

it("shows only Claude when only Claude is returned", () => {
  mockData = [{ provider: "Claude", meters: [fiveHour()] }];
  render(<UsagePanel />);
  const toggle = screen.getByRole("button", { name: /usage/i });
  if (toggle.getAttribute("aria-expanded") !== "true") fireEvent.click(toggle);
  expect(screen.getByText("Claude")).toBeTruthy();
  expect(screen.queryByText("Copilot")).toBeNull();
});
