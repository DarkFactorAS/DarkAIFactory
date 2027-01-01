import { useRef, useState } from "react";
import { approvePlan, approveTask, getApprovalConflicts } from "./agentApi.js";

/**
 * Shared approval flow (DFAI-806). start(task, kind) asks the server which tasks of the project are running. Without
 * running tasks the task is approved at once with mode 'run'; otherwise the queue dialog opens and the user chooses
 * 'queue' or 'run'. kind is 'approve' (planning approval) or 'approve-plan' (sparring).
 * Returns { start, dialog, busy, error }: busy is the key of the task being approved (or null), error is
 * { key, message } of the last failure (or null) and dialog holds the props of ApprovalQueueDialog.
 */
export default function useApprovalFlow({ onApproved, onError } = {}) {
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const [pending, setPending] = useState(null);
  const guard = useRef(false);

  const approve = async (task, kind, mode) => {
    const call = kind === "approve-plan" ? approvePlan : approveTask;
    await call(task.key, mode);
    await onApproved?.(task, kind, mode);
  };

  const run = async (task, kind, body) => {
    if (guard.current) return;
    guard.current = true;
    setBusy(task.key);
    setError(null);
    try {
      await body();
    } catch (e) {
      setError({ key: task.key, message: e?.message || "approve failed" });
      onError?.(e);
    } finally {
      guard.current = false;
      setBusy(null);
    }
  };

  const start = (task, kind = "approve") =>
    run(task, kind, async () => {
      const conflicts = await getApprovalConflicts(task.key);
      const running = Array.isArray(conflicts?.running) ? conflicts.running : [];
      if (running.length === 0) await approve(task, kind, "run");
      else setPending({ task, kind, running });
    });

  const choose = (mode) => {
    const current = pending;
    if (!current) return;
    setPending(null);
    return run(current.task, current.kind, () => approve(current.task, current.kind, mode));
  };

  return {
    start,
    busy,
    error,
    dialog: {
      open: pending !== null,
      running: pending?.running ?? [],
      onQueue: () => choose("queue"),
      onRunNow: () => choose("run"),
      onCancel: () => setPending(null),
    },
  };
}
