import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";

let mockData = [];
vi.mock("./useApiData.js", () => ({
  default: () => ({ data: mockData, loading: false, error: null, reload: mockReload }),
}));
const mockReload = vi.fn();
const mockResume = vi.fn();
vi.mock("./llmModelApi.js", () => ({ resumeLlmProviderAutoPause: (p) => mockResume(p) }));

let mockCanEdit = true;
vi.mock("./auth.jsx", () => ({ useAuth: () => ({ canEdit: mockCanEdit }) }));
const mockMeasure = vi.fn();
const mockProbe = vi.fn();
vi.mock("./usageApi.js", () => ({ measureUsage: () => mockMeasure(), getUsageProbe: (id) => mockProbe(id) }));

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

function renderPaused(extra, expand = true) {
  mockData = [{ provider: "Claude", meters: [fiveHour()], ...extra }];
  render(<UsagePanel />);
  const toggle = screen.getByRole("button", { name: /usage/i });
  if (expand && toggle.getAttribute("aria-expanded") !== "true") fireEvent.click(toggle);
  if (!expand && toggle.getAttribute("aria-expanded") === "true") fireEvent.click(toggle);
}

it("shows reason, reset estimate and resume button for an auto-paused provider", () => {
  renderPaused({ autoPaused: true, autoPauseReason: "Claude weekly 93%", autoPauseResetsAt: "2026-01-01T14:00:00Z" });
  expect(screen.getByTestId("usage-autopaused-Claude").textContent).toContain(
    "auto-paused: Claude weekly 93% · bar resets ~in 2 h 0 min",
  );
  const btn = screen.getByTestId("usage-resume-Claude");
  expect(btn.getAttribute("aria-label")).toBe("Resume Claude until the bar resets");
});

it("resume button calls the API and reloads usage", async () => {
  mockResume.mockResolvedValue(null);
  mockReload.mockClear();
  renderPaused({ autoPaused: true, autoPauseReason: "x", autoPauseResetsAt: null });
  fireEvent.click(screen.getByTestId("usage-resume-Claude"));
  await waitFor(() => expect(mockReload).toHaveBeenCalled());
  expect(mockResume).toHaveBeenCalledWith("Claude");
});

it("shows an alert when resume fails", async () => {
  mockResume.mockRejectedValue(new Error("boom"));
  renderPaused({ autoPaused: true, autoPauseReason: "x" });
  fireEvent.click(screen.getByTestId("usage-resume-Claude"));
  expect((await screen.findByRole("alert")).textContent).toBe("boom");
});

it("shows paused manually without a resume button, even when also auto-paused", () => {
  renderPaused({ paused: true, autoPaused: true, autoPauseReason: "x" });
  expect(screen.getByTestId("usage-paused-Claude").textContent).toContain("paused manually");
  expect(screen.queryByTestId("usage-resume-Claude")).toBeNull();
  expect(screen.queryByTestId("usage-autopaused-Claude")).toBeNull();
});

it("shows a pause hint in the collapsed header", () => {
  renderPaused({ autoPaused: true, autoPauseReason: "x" }, false);
  expect(screen.getByTestId("usage-paused-hint")).toBeTruthy();
});

it("shows no pause UI without pause flags", () => {
  renderPaused({});
  expect(screen.queryByTestId("usage-resume-Claude")).toBeNull();
  expect(screen.queryByTestId("usage-paused-Claude")).toBeNull();
});

// --- Measure now ---

function renderMeasure() {
  mockData = [{ provider: "Claude", meters: [fiveHour()] }];
  mockReload.mockClear();
  mockMeasure.mockReset();
  mockProbe.mockReset();
  render(<UsagePanel />);
}

it("renders the measure button next to, not inside, the collapse button", () => {
  mockCanEdit = true;
  renderMeasure();
  const measure = screen.getByTestId("usage-measure");
  const toggle = screen.getByRole("button", { name: /AI Usage/ });
  expect(toggle.contains(measure)).toBe(false);
  expect(measure.parentElement.parentElement).toBe(toggle.parentElement);
});

it("hides the measure button when canEdit is false", () => {
  mockCanEdit = false;
  renderMeasure();
  expect(screen.queryByTestId("usage-measure")).toBeNull();
  mockCanEdit = true;
});

it("posts a measurement without toggling the panel and disables the button meanwhile", async () => {
  mockCanEdit = true;
  renderMeasure();
  let resolve;
  mockMeasure.mockReturnValue(new Promise((r) => (resolve = r)));
  const toggle = screen.getByRole("button", { name: /AI Usage/ });
  const before = toggle.getAttribute("aria-expanded");
  fireEvent.click(screen.getByTestId("usage-measure"));
  expect(mockMeasure).toHaveBeenCalled();
  expect(screen.getByTestId("usage-measure").disabled).toBe(true);
  expect(screen.getByTestId("usage-measure").textContent).toBe("Measuring…");
  expect(toggle.getAttribute("aria-expanded")).toBe(before);
  resolve({});
  await waitFor(() => expect(screen.getByTestId("usage-measure").disabled).toBe(false));
});

it("reloads usage when the probe goes from pending to done", async () => {
  renderMeasure();
  mockMeasure.mockResolvedValue({ claudeProbe: { id: "p1", status: "pending" } });
  mockProbe.mockResolvedValue({ id: "p1", status: "done" });
  fireEvent.click(screen.getByTestId("usage-measure"));
  await waitFor(() => expect(mockReload).toHaveBeenCalledTimes(2), { timeout: 5000 });
  expect(mockProbe).toHaveBeenCalledWith("p1");
  expect(screen.queryByTestId("usage-measure-status")).toBeNull();
});

it("shows busy status", async () => {
  renderMeasure();
  mockMeasure.mockResolvedValue({ claudeProbe: { id: "p1", status: "running" } });
  mockProbe.mockResolvedValue({ id: "p1", status: "busy" });
  fireEvent.click(screen.getByTestId("usage-measure"));
  expect((await screen.findByTestId("usage-measure-status", {}, { timeout: 5000 })).textContent).toBe("Claude: busy, try later");
});

it("shows failed status with the error as title", async () => {
  renderMeasure();
  mockMeasure.mockResolvedValue({ claudeProbe: { id: "p1", status: "pending" } });
  mockProbe.mockResolvedValue({ id: "p1", status: "failed", error: "boom" });
  fireEvent.click(screen.getByTestId("usage-measure"));
  const status = await screen.findByTestId("usage-measure-status", {}, { timeout: 5000 });
  expect(status.textContent).toBe("Claude: measurement failed");
  expect(status.getAttribute("title")).toBe("boom");
});

it("shows a request error as an alert", async () => {
  renderMeasure();
  mockMeasure.mockRejectedValue(new Error("nope"));
  fireEvent.click(screen.getByTestId("usage-measure"));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
});
