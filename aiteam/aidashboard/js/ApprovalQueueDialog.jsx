import { useEffect, useRef } from "react";

/**
 * Asks whether an approved task is queued behind, or runs alongside, the other tasks running in its project (DFAI-806).
 * Queue is the default button and has the focus. Props come from useApprovalFlow().dialog.
 */
export default function ApprovalQueueDialog({ open, running = [], onQueue, onRunNow, onCancel }) {
  const queueRef = useRef(null);
  useEffect(() => {
    if (open) queueRef.current?.focus();
  }, [open]);
  if (!open) return null;
  const button = "rounded px-3 py-1 focus:outline-none focus:ring-2 focus:ring-sky-400";
  return (
    <div
      className="fixed inset-0 z-[70] flex items-center justify-center bg-black/50 p-4"
      onKeyDown={(e) => e.key === "Escape" && onCancel?.()}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="Other tasks are running in this project"
        data-testid="approval-queue-dialog"
        className="w-full max-w-md rounded border border-slate-200 bg-white p-4 text-sm text-slate-900 shadow-lg dark:border-slate-600 dark:bg-slate-800 dark:text-white"
      >
        <h2 className="text-base font-semibold">Other tasks are running in this project</h2>
        <ul data-testid="approval-running-list" className="mt-3 space-y-1">
          {running.map((t) => (
            <li key={t.key} className="flex flex-wrap gap-x-2">
              <span className="font-mono font-semibold">{t.key}</span>
              <span>{t.title}</span>
              {(t.stepName ?? t.step) && <span className="text-slate-500 dark:text-slate-400">({t.stepName ?? t.step})</span>}
            </li>
          ))}
        </ul>
        <p className="mt-3 text-xs text-slate-600 dark:text-slate-300">
          Queue starts the task after the listed tasks are done. Run now starts it immediately.
        </p>
        <div className="mt-4 flex justify-end gap-2">
          <button
            type="button"
            data-testid="approval-cancel"
            onClick={onCancel}
            className={`${button} bg-slate-200 text-slate-900 hover:bg-slate-300 dark:bg-slate-700 dark:text-white dark:hover:bg-slate-600`}
          >
            Cancel
          </button>
          <button
            type="button"
            data-testid="approval-run-now"
            onClick={onRunNow}
            className={`${button} bg-amber-600 text-white hover:bg-amber-700`}
          >
            Run now
          </button>
          <button
            type="button"
            ref={queueRef}
            data-testid="approval-queue"
            onClick={onQueue}
            className={`${button} bg-green-600 text-white hover:bg-green-700`}
          >
            Queue
          </button>
        </div>
      </div>
    </div>
  );
}
