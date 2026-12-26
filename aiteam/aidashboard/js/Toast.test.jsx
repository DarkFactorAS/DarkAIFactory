import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, render, screen } from "@testing-library/react";
import { TOAST_DURATION_MS, ToastProvider, useToast } from "./Toast.jsx";

let showFn;
function Caller({ msg }) {
  const show = useToast();
  showFn = show;
  return <button onClick={() => show(msg)}>go</button>;
}

beforeEach(() => vi.useFakeTimers());
afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

it("shows the message in a status element", () => {
  render(<ToastProvider><Caller /></ToastProvider>);
  act(() => showFn("Hello"));
  expect(screen.getByRole("status").textContent).toBe("Hello");
});

it("disappears after the duration", () => {
  render(<ToastProvider><Caller /></ToastProvider>);
  act(() => showFn("Hello"));
  act(() => { vi.advanceTimersByTime(TOAST_DURATION_MS); });
  expect(screen.queryByTestId("toast")).toBeNull();
});

it("second show replaces the first and restarts the timer", () => {
  render(<ToastProvider><Caller /></ToastProvider>);
  act(() => showFn("First"));
  act(() => { vi.advanceTimersByTime(3000); });
  act(() => showFn("Second"));
  expect(screen.queryByText("First")).toBeNull();
  expect(screen.getByText("Second")).toBeTruthy();
  act(() => { vi.advanceTimersByTime(TOAST_DURATION_MS - 1); });
  expect(screen.getByText("Second")).toBeTruthy();
  act(() => { vi.advanceTimersByTime(1); });
  expect(screen.queryByTestId("toast")).toBeNull();
});

it("is a no-op without a provider", () => {
  render(<Caller />);
  expect(() => showFn("x")).not.toThrow();
  expect(screen.queryByTestId("toast")).toBeNull();
});
