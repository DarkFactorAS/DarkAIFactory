// @vitest-environment jsdom
import { afterEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import AgentMetrics, { MetricsRangeToggle, formatCost, formatCount, formatDuration, metricsDetails } from "./AgentMetrics.jsx";

afterEach(cleanup);

const t = { succeeded: 3, failed: 1, wallClockMs: 3725000, avgWallClockMs: 65000, llmDurationMs: 5000, avgLlmDurationMs: 1000, inputTokens: 1000, outputTokens: 500, toolCalls: 7, costUsd: 1.2345 };

test("formatters", () => {
  expect(formatDuration(null)).toBe("N/A");
  expect(formatDuration(3725000)).toBe("1h 2m");
  expect(formatDuration(65000)).toBe("1m 5s");
  expect(formatDuration(4000)).toBe("4s");
  expect(formatCount(null)).toBe("N/A");
  expect(formatCount(1234)).toBe("1,234");
  expect(formatCost(null)).toBe("N/A");
  expect(formatCost(1.2)).toBe("$1.20");
  expect(metricsDetails({})).toContain("Total tokens: N/A");
  expect(metricsDetails(t)).toContain("Total tokens: 1,500");
  expect(metricsDetails(t)).toContain("Cost: $1.2345");
});

test("renders nothing without metrics", () => {
  const { container } = render(<AgentMetrics metrics={null} />);
  expect(container.innerHTML).toBe("");
});

test("shows summary and toggles details", () => {
  render(<AgentMetrics metrics={{ allTime: t, last7Days: { ...t, succeeded: 1, failed: 0 } }} />);
  expect(screen.getByTestId("agent-metrics-row").textContent).toContain("3/4 ok");
  const details = screen.getByTestId("agent-metrics-details");
  expect(details.hidden).toBe(true);
  const info = screen.getByTestId("agent-metrics-info");
  fireEvent.mouseEnter(info);
  expect(details.hidden).toBe(false);
  fireEvent.keyDown(info, { key: "Escape" });
  expect(details.hidden).toBe(true);
  fireEvent.focus(info);
  expect(details.hidden).toBe(false);
  fireEvent.keyDown(info, { key: "a" });
  fireEvent.blur(info);
  expect(details.hidden).toBe(true);
  fireEvent.mouseEnter(info);
  fireEvent.mouseLeave(info);
  expect(details.hidden).toBe(true);
});

test("uses the requested range and the toggle reports clicks", () => {
  const { rerender } = render(<AgentMetrics metrics={{ allTime: t, last7Days: { ...t, succeeded: 1, failed: 0 } }} range="last7Days" />);
  expect(screen.getByTestId("agent-metrics-row").textContent).toContain("1/1 ok");
  rerender(<div />);
  const onChange = vi.fn();
  render(<MetricsRangeToggle range="allTime" onChange={onChange} />);
  fireEvent.click(screen.getByLabelText("Last 7 days"));
  expect(onChange).toHaveBeenCalledWith("last7Days");
  expect(screen.getByLabelText("All time").getAttribute("aria-pressed")).toBe("true");
});
