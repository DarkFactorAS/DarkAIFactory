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
  const toggle = screen.getByTestId("usage-toggle");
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
  const toggle = screen.getByTestId("usage-toggle");
  if (toggle.getAttribute("aria-expanded") !== "true") fireEvent.click(toggle);
  expect(screen.getByText("Claude")).toBeTruthy();
  expect(screen.queryByText("Copilot")).toBeNull();
});

function renderPaused(extra) {
  mockData = [{ provider: "Claude", meters: [fiveHour()], ...extra }];
  render(<UsagePanel />);
  const toggle = screen.getByTestId("usage-toggle");
  if (toggle.getAttribute("aria-expanded") !== "true") fireEvent.click(toggle);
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
  const toggle = screen.getByTestId("usage-toggle");
  expect(toggle.contains(measure)).toBe(false);
  expect(measure.parentElement.parentElement).toBe(toggle.parentElement);
});

it("places usage-toggle last in the header, after usage-measure", () => {
  mockCanEdit = true;
  renderMeasure();
  const toggle = screen.getByTestId("usage-toggle");
  const h2 = toggle.parentElement;
  expect(h2.lastElementChild).toBe(toggle);
  const measure = screen.getByTestId("usage-measure");
  expect(measure.compareDocumentPosition(toggle) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  const title = screen.getByRole("button", { name: /AI Usage/ });
  expect(title.getAttribute("aria-expanded")).toBeNull();
  expect(title.getAttribute("aria-controls")).toBeNull();
});

it("toggles usage-toggle's aria-expanded when the title button is clicked", () => {
  mockCanEdit = true;
  renderMeasure();
  const toggle = screen.getByTestId("usage-toggle");
  const before = toggle.getAttribute("aria-expanded");
  fireEvent.click(screen.getByRole("button", { name: /AI Usage/ }));
  expect(toggle.getAttribute("aria-expanded")).not.toBe(before);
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
  const toggle = screen.getByTestId("usage-toggle");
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

// --- Compact view ---

const toggleButton = () => screen.getByTestId("usage-toggle");

function renderCompact(meters, provider = "Claude", extra = {}) {
  mockData = [{ provider, meters: Array.isArray(meters) ? meters : [meters], ...extra }];
  render(<UsagePanel />);
}

it("renders the compact view by default and not the full view", () => {
  renderCompact(fiveHour());
  expect(screen.getByTestId("usage-compact")).toBeTruthy();
  expect(toggleButton().getAttribute("aria-expanded")).toBe("false");
  expect(screen.queryByTestId("usage-meter-five_hour")).toBeNull();
});

it("shows label, percent and time to reset in the five_hour compact row", () => {
  renderCompact(fiveHour());
  const row = screen.getByTestId("usage-compact-meter-five_hour");
  expect(within(row).getByText("5h")).toBeTruthy();
  expect(within(row).getByText("50 %")).toBeTruthy();
  expect(within(row).getByText("in 3 h 0 min")).toBeTruthy();
});

it("prefixes estimates with ~ in the compact row", () => {
  renderCompact(fiveHour({ basis: "estimate" }));
  expect(within(screen.getByTestId("usage-compact-meter-five_hour")).getByText("~50 %")).toBeTruthy();
});

it("shows a dash for a null percent in the compact row", () => {
  renderCompact(fiveHour({ percent: null, basis: "none" }));
  expect(within(screen.getByTestId("usage-compact-meter-five_hour")).getByText("–")).toBeTruthy();
});

it("shows no reset text in the compact row without resetsAt", () => {
  renderCompact(fiveHour({ resetsAt: null }));
  expect(screen.getByTestId("usage-compact-meter-five_hour").textContent).not.toContain("in ");
});

it("labels weekly and monthly compact rows", () => {
  renderCompact(fiveHour({ window: "weekly" }));
  expect(within(screen.getByTestId("usage-compact-meter-weekly")).getByText("Week")).toBeTruthy();
  cleanup();
  renderCompact(fiveHour({ window: "monthly" }), "Copilot");
  expect(within(screen.getByTestId("usage-compact-meter-monthly")).getByText("Month")).toBeTruthy();
});

it("switches to the full view on clicking the compact list and back via the header", () => {
  renderCompact(fiveHour());
  fireEvent.click(screen.getByTestId("usage-compact"));
  expect(toggleButton().getAttribute("aria-expanded")).toBe("true");
  expect(screen.getByTestId("usage-meter-five_hour")).toBeTruthy();
  expect(screen.queryByTestId("usage-compact")).toBeNull();
  fireEvent.click(toggleButton());
  expect(toggleButton().getAttribute("aria-expanded")).toBe("false");
  expect(screen.getByTestId("usage-compact")).toBeTruthy();
});

it("opens details using the compact view's native button", () => {
  renderCompact(fiveHour());
  const details = screen.getByRole("button", { name: "Show details" });
  expect(details.tagName).toBe("BUTTON");
  details.focus();
  expect(document.activeElement).toBe(details);
  fireEvent.click(details);
  expect(toggleButton().getAttribute("aria-expanded")).toBe("true");
});

it("uses the Claude orb colour in the compact view", () => {
  renderCompact(fiveHour());
  const row = screen.getByTestId("usage-compact-meter-five_hour");
  const fill = within(row).getByRole("meter").firstElementChild;
  expect(fill.style.background).toMatch(/104,\s*226,\s*170/);
  expect(screen.getByText("Claude").style.color).toMatch(/104,\s*226,\s*170/);
});

it("uses the Copilot orb colour in the compact view", () => {
  renderCompact(fiveHour({ window: "monthly", windowStart: null }), "Copilot");
  const row = screen.getByTestId("usage-compact-meter-monthly");
  expect(within(row).getByRole("meter").firstElementChild.style.background).toMatch(/120,\s*156,\s*255/);
  expect(screen.getByText("Copilot").style.color).toMatch(/120,\s*156,\s*255/);
});

it.each([
  [85, "bg-amber-500", "text-amber-600"],
  [95, "bg-red-500", "text-red-600"],
])("colours the compact five_hour fill and percent at %s %%", (percent, fill, text) => {
  renderCompact(fiveHour({ percent }));
  const row = screen.getByTestId("usage-compact-meter-five_hour");
  expect(within(row).getByRole("meter").firstElementChild.className).toContain(fill);
  expect(within(row).getByText(`${percent} %`).className).toContain(text);
});

it.each([[{ paused: true }], [{ autoPaused: true, autoPauseReason: "x" }]])(
  "shows a paused marker in the compact view for %o without full-view details",
  (extra) => {
    renderCompact(fiveHour(), "Claude", extra);
    expect(screen.getByTestId("usage-compact-paused-Claude")).toBeTruthy();
    expect(screen.queryByTestId("usage-resume-Claude")).toBeNull();
    expect(screen.queryByTestId("usage-pace")).toBeNull();
    expect(screen.queryByTestId("usage-pace-marker")).toBeNull();
    expect(screen.queryByText(/Estimates –/)).toBeNull();
  },
);
