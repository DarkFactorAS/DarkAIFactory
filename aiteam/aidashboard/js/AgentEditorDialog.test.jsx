// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

vi.mock("./AgentEditor.jsx", () => ({
  default: ({ agent, onCancel, onSaved, onDeleted }) => (
    <form>
      <input />
      <button type="button" onClick={onSaved}>saved</button>
      <button type="button" onClick={onDeleted}>deleted</button>
      <button type="button" onClick={onCancel}>cancel-inner</button>
      <span>{agent?.name ?? "none"}</span>
    </form>
  ),
}));
import AgentEditorDialog from "./AgentEditorDialog.jsx";

beforeEach(() => {
  HTMLDialogElement.prototype.showModal = vi.fn(function () {
    this.open = true;
  });
  HTMLDialogElement.prototype.close = vi.fn(function () {
    this.open = false;
  });
});
afterEach(cleanup);

test("renders nothing when closed", () => {
  const { container } = render(<AgentEditorDialog open={false} />);
  expect(container.innerHTML).toBe("");
});

test("opens modally for a new agent and wires callbacks", () => {
  const onSave = vi.fn(), onCancel = vi.fn(), onDeleted = vi.fn();
  const { unmount } = render(<AgentEditorDialog open onSave={onSave} onCancel={onCancel} onDeleted={onDeleted} />);
  expect(HTMLDialogElement.prototype.showModal).toHaveBeenCalled();
  expect(screen.getByText("Create agent")).toBeTruthy();
  fireEvent.click(screen.getByText("saved"));
  fireEvent.click(screen.getByText("deleted"));
  fireEvent.click(screen.getByLabelText("Close agent editor"));
  const dialog = screen.getByTestId("agent-editor-dialog");
  fireEvent.click(dialog);
  fireEvent.click(screen.getByText("none"));
  fireEvent(dialog, new Event("cancel", { cancelable: true }));
  expect(onSave).toHaveBeenCalled();
  expect(onDeleted).toHaveBeenCalled();
  expect(onCancel).toHaveBeenCalledTimes(3);
  unmount();
  expect(HTMLDialogElement.prototype.close).toHaveBeenCalled();
});

test("shows the agent name when editing", () => {
  render(<AgentEditorDialog open agent={{ id: 1, name: "Steve" }} onCancel={() => {}} />);
  expect(screen.getByText("Edit Steve")).toBeTruthy();
});
