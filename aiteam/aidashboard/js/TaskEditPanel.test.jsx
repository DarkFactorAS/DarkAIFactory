// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const request = vi.hoisted(() => vi.fn());
vi.mock("./TaskEditor.jsx", () => ({ request }));
import TaskEditPanel from "./TaskEditPanel.jsx";

beforeEach(() => {
  request.mockReset();
  request.mockResolvedValue(null);
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const task = { key: "DF-1", summary: "Sum", description: "Desc", flags: ["alpha", "beta"] };

test("saves summary and description once", async () => {
  const onSaved = vi.fn();
  render(<TaskEditPanel task={task} onClose={() => {}} onSaved={onSaved} />);
  fireEvent.change(screen.getByLabelText("Title"), { target: { value: "New" } });
  fireEvent.change(screen.getByLabelText("Description"), { target: { value: "Body" } });
  fireEvent.submit(screen.getByTestId("ai-task-edit-form"));
  fireEvent.submit(screen.getByTestId("ai-task-edit-form")); // double submit ignored
  await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  expect(request).toHaveBeenCalledTimes(1);
  expect(request).toHaveBeenCalledWith("/api/tasks/DF-1", { method: "PUT", body: JSON.stringify({ summary: "New", description: "Body" }) });
});

test("shows save error and allows retry", async () => {
  request.mockRejectedValueOnce(new Error("nope"));
  const onSaved = vi.fn();
  render(<TaskEditPanel task={{ key: "DF-1" }} onClose={() => {}} onSaved={onSaved} />);
  expect(screen.getByText("No labels")).toBeTruthy();
  fireEvent.change(screen.getByLabelText("Title"), { target: { value: "x" } });
  fireEvent.submit(screen.getByTestId("ai-task-edit-form"));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
  expect(onSaved).not.toHaveBeenCalled();
  fireEvent.submit(screen.getByTestId("ai-task-edit-form"));
  await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
  expect(request).toHaveBeenCalledTimes(2);
});

test("removes a label, reports and hides it; errors are shown", async () => {
  const onLabelsChanged = vi.fn();
  const onClose = vi.fn();
  const { rerender } = render(<TaskEditPanel task={task} onClose={onClose} onSaved={() => {}} onLabelsChanged={onLabelsChanged} />);
  fireEvent.click(screen.getByTestId("ai-task-edit-remove-label-alpha"));
  await waitFor(() => expect(screen.queryByTestId("ai-task-edit-remove-label-alpha")).toBeNull());
  expect(request).toHaveBeenCalledWith("/api/tasks/DF-1/flags/alpha", { method: "DELETE" });
  expect(onLabelsChanged).toHaveBeenCalled();
  rerender(<TaskEditPanel task={{ ...task, flags: ["beta"] }} onClose={onClose} onSaved={() => {}} />);
  request.mockRejectedValueOnce(new Error("cannot"));
  fireEvent.click(screen.getByTestId("ai-task-edit-remove-label-beta"));
  expect((await screen.findByRole("alert")).textContent).toBe("cannot");
  fireEvent.click(screen.getByText("Cancel"));
  expect(onClose).toHaveBeenCalled();
});
