import { useEffect, useState } from "react";
import useCardAction from "./useCardAction.js";
import useApprovalFlow from "./useApprovalFlow.js";
import { hasFlag } from "./TaskDetail.jsx";
import { getWaitingAlertMinutes, mergeTask } from "./agentApi.js";
import { isSubtasksOpen } from "./subtaskExpand.js";
import { DEFAULT_WAITING_ALERT_MINUTES } from "./waitingDuration.js";

/**
 * Shared card state: subtask expand overrides (DFAI-354), optimistic merge requests, and the merge and
 * approve-plan actions. Used by every list that renders TaskCard so only one copy exists.
 */
export function useTaskCardActions({ tasks, mergeRequestedLabel, reload }) {
  // Per-parent user overrides (lowercase key -> open). Without an override the list is open when the completed
  // percentage is above 0. Not persisted.
  const [subtaskOverrides, setSubtaskOverrides] = useState(() => new Map());
  const toggleSubtasks = (task) =>
    setSubtaskOverrides((prev) => {
      const next = new Map(prev);
      next.set(String(task.key).toLowerCase(), !isSubtasksOpen(task, prev));
      return next;
    });
  const [mergeRequestedKeys, setMergeRequestedKeys] = useState([]);
  // Reconcile the optimistic state with each refresh: once the server labels no longer carry the
  // merge-requested label (e.g. the request failed), drop the local override so the user can retry.
  useEffect(() => {
    if (!Array.isArray(tasks)) return;
    setMergeRequestedKeys((prev) => {
      const next = prev.filter((key) => {
        const task = tasks.find((t) => t.key === key);
        return task && hasFlag(task.labels, mergeRequestedLabel);
      });
      return next.length === prev.length ? prev : next;
    });
  }, [tasks, mergeRequestedLabel]);
  const { busyKey: mergeBusy, error: mergeError, run: requestMerge } = useCardAction(mergeTask, {
    fallbackMessage: "merge failed",
    onSuccess: (key) => {
      setMergeRequestedKeys((prev) => [...prev, key]);
      reload();
    },
  });
  const approval = useApprovalFlow({ onApproved: () => reload() });
  const approveBusy = approval.busy;
  const approveError = approval.error;
  const requestApprove = (key) => approval.start({ key }, "approve-plan");
  const approvalDialog = approval.dialog;
  return { subtaskOverrides, toggleSubtasks, mergeRequestedKeys, mergeBusy, mergeError, requestMerge, approveBusy, approveError, requestApprove, approvalDialog };
}

/** Waiting-for-input clock: re-renders about once a minute; the alert threshold comes from settings. */
export function useWaitingClock() {
  const [nowMs, setNowMs] = useState(() => Date.now());
  useEffect(() => {
    const id = setInterval(() => setNowMs(Date.now()), 60000);
    return () => clearInterval(id);
  }, []);
  const [waitingAlertMinutes, setWaitingAlertMinutes] = useState(DEFAULT_WAITING_ALERT_MINUTES);
  useEffect(() => {
    let cancelled = false;
    getWaitingAlertMinutes()
      .then((body) => {
        if (!cancelled && Number.isInteger(body?.waitingAlertMinutes)) setWaitingAlertMinutes(body.waitingAlertMinutes);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [nowMs]);
  return { nowMs, waitingAlertMinutes };
}
