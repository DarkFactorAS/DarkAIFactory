// @vitest-environment jsdom
import { afterEach, describe, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const api = vi.hoisted(() => ({
  getActiveStatuses: vi.fn(),
  saveActiveStatuses: vi.fn(),
  getAiLabels: vi.fn(),
  saveAiLabels: vi.fn(),
  getCardLabels: vi.fn(),
  saveCardLabels: vi.fn(),
}));
vi.mock("./agentApi.js", () => api);

import ActiveStatusesEditor, { parseStatuses } from "./ActiveStatusesEditor.jsx";
import AiLabelsEditor, { parseLabels } from "./AiLabelsEditor.jsx";
import CardLabelsEditor from "./CardLabelsEditor.jsx";
import ThemeToggle from "./ThemeToggle.jsx";

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

test("parse helpers trim and de-duplicate", () => {
  expect(parseStatuses("A, a, B ,, C")).toEqual(["A", "B", "C"]);
  expect(parseLabels("x y,x  z")).toEqual(["x", "y", "z"]);
});

const cases = [
  ["ActiveStatusesEditor", ActiveStatusesEditor, "getActiveStatuses", "saveActiveStatuses", "statuses", "active-statuses-input"],
  ["AiLabelsEditor", AiLabelsEditor, "getAiLabels", "saveAiLabels", "labels", "ai-labels-input"],
  ["CardLabelsEditor", CardLabelsEditor, "getCardLabels", "saveCardLabels", "labels", "card-labels-input"],
];

describe.each(cases)("%s", (_name, Editor, getFn, saveFn, field, inputId) => {
  test("loads, saves and reports", async () => {
    api[getFn].mockResolvedValue({ [field]: ["a", "b"] });
    api[saveFn].mockResolvedValue({});
    const onSaved = vi.fn();
    const onCancel = vi.fn();
    const { container } = render(<Editor onSaved={onSaved} onCancel={onCancel} />);
    const input = container.querySelector(`#${inputId}`);
    await waitFor(() => expect(input.value).toBe("a, b"));
    fireEvent.change(input, { target: { value: "c, d" } });
    fireEvent.click(screen.getByText("Save"));
    await waitFor(() => expect(onSaved).toHaveBeenCalled());
    expect(api[saveFn]).toHaveBeenCalledWith(["c", "d"]);
    fireEvent.click(screen.getByText("Cancel"));
    expect(onCancel).toHaveBeenCalled();
  });

  test("handles missing list and load error", async () => {
    api[getFn].mockResolvedValueOnce({});
    const { container, unmount } = render(<Editor onSaved={() => {}} onCancel={() => {}} />);
    await waitFor(() => expect(container.querySelector(`#${inputId}`).disabled).toBe(false));
    expect(container.querySelector(`#${inputId}`).value).toBe("");
    unmount();
    api[getFn].mockRejectedValueOnce(new Error("load boom"));
    render(<Editor onSaved={() => {}} onCancel={() => {}} />);
    expect((await screen.findByRole("alert")).textContent).toBe("load boom");
  });

  test("shows save error", async () => {
    api[getFn].mockResolvedValue({ [field]: [] });
    api[saveFn].mockRejectedValue(new Error("save boom"));
    const onSaved = vi.fn();
    const { container } = render(<Editor onSaved={onSaved} onCancel={() => {}} />);
    await waitFor(() => expect(container.querySelector(`#${inputId}`).disabled).toBe(false));
    fireEvent.click(screen.getByText("Save"));
    expect((await screen.findByRole("alert")).textContent).toBe("save boom");
    expect(onSaved).not.toHaveBeenCalled();
  });
});

test("ThemeToggle reports the picked theme", () => {
  const onChange = vi.fn();
  render(<ThemeToggle theme="system" onChange={onChange} />);
  fireEvent.change(screen.getByRole("combobox"), { target: { value: "dark" } });
  expect(onChange).toHaveBeenCalledWith("dark");
});
