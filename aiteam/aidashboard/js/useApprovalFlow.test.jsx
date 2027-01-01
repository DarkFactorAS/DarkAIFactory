// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({ approvePlan: vi.fn(), approveTask: vi.fn(), getApprovalConflicts: vi.fn() }));
import * as api from "./agentApi.js";
import ApprovalQueueDialog from "./ApprovalQueueDialog.jsx";
import useApprovalFlow from "./useApprovalFlow.js";

const onApproved = vi.fn();
function Harness({ kind }) {
  const flow = useApprovalFlow({ onApproved });
  return (
    <div>
      <button data-testid="go" onClick={() => flow.start({ key: "A-1" }, kind)} />
      {flow.error && <p role="alert">{flow.error.message}</p>}
      <ApprovalQueueDialog {...flow.dialog} />
    </div>
  );
}
beforeEach(() => {
  vi.clearAllMocks();
  api.approveTask.mockResolvedValue({});
  api.approvePlan.mockResolvedValue({});
});
afterEach(cleanup);

test("nothing running approves directly with mode run", async () => {
  api.getApprovalConflicts.mockResolvedValue({ running: [] });
  render(<Harness kind="approve" />);
  fireEvent.click(screen.getByTestId("go"));
  await waitFor(() => expect(api.approveTask).toHaveBeenCalledWith("A-1", "run"));
  expect(screen.queryByTestId("approval-queue")).toBeNull();
  expect(onApproved).toHaveBeenCalled();
});

test("running tasks open the dialog; Queue sends queue and focuses by default", async () => {
  api.getApprovalConflicts.mockResolvedValue({ running: [{ key: "B-2", title: "Busy", stepName: "Build" }] });
  render(<Harness kind="approve-plan" />);
  fireEvent.click(screen.getByTestId("go"));
  await screen.findByText("Other tasks are running in this project", { selector: "h2" });
  expect(screen.getByText("B-2")).toBeTruthy();
  expect(screen.getByText("(Build)")).toBeTruthy();
  expect(document.activeElement).toBe(screen.getByTestId("approval-queue"));
  fireEvent.click(screen.getByTestId("approval-queue"));
  await waitFor(() => expect(api.approvePlan).toHaveBeenCalledWith("A-1", "queue"));
  expect(screen.queryByTestId("approval-queue")).toBeNull();
});

test("Run now sends run and Cancel sends nothing", async () => {
  api.getApprovalConflicts.mockResolvedValue({ running: [{ key: "B-2", title: "Busy", stepName: "Build" }] });
  render(<Harness kind="approve" />);
  fireEvent.click(screen.getByTestId("go"));
  fireEvent.click(await screen.findByTestId("approval-cancel"));
  expect(api.approveTask).not.toHaveBeenCalled();
  expect(screen.queryByTestId("approval-queue")).toBeNull();
  fireEvent.click(screen.getByTestId("go"));
  fireEvent.click(await screen.findByTestId("approval-run-now"));
  await waitFor(() => expect(api.approveTask).toHaveBeenCalledWith("A-1", "run"));
});

test("a failed conflict check shows the error and does not approve", async () => {
  api.getApprovalConflicts.mockRejectedValue(new Error("nope"));
  render(<Harness kind="approve" />);
  fireEvent.click(screen.getByTestId("go"));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
  expect(api.approveTask).not.toHaveBeenCalled();
});
