import { useEffect, useRef, useState } from "react";
import {
  getCopilotReviewTimeoutMinutes,
  getStuckTaskMinutes,
  getWaitingAlertMinutes,
  saveCopilotReviewTimeoutMinutes,
  saveStuckTaskMinutes,
  saveWaitingAlertMinutes,
} from "./agentApi.js";

const isValid = (v, min) => /^[0-9]+$/.test(v.trim()) && Number(v) >= min;

// One independent threshold form: loads its value on mount (a load failure keeps the default, and a
// late load never overwrites a value the user has already edited) and saves it on submit.
function ThresholdForm({ id, label, help, defaultValue, field, load, save, className, min = 1 }) {
  const [value, setValue] = useState(defaultValue);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  // Set once the user edits the field so a late initial load does not overwrite their draft.
  const editedRef = useRef(false);

  useEffect(() => {
    let cancelled = false;
    load()
      .then((body) => {
        if (!cancelled && !editedRef.current && Number.isInteger(body?.[field])) setValue(String(body[field]));
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const valid = isValid(value, min);

  async function handleSave(event) {
    event.preventDefault();
    if (!valid || saving) return;
    setSaving(true);
    setError(null);
    try {
      const saved = await save(Number(value));
      if (Number.isInteger(saved?.[field])) setValue(String(saved[field]));
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={handleSave} className={className}>
      <label htmlFor={id} className="block text-sm font-semibold">
        {label}
      </label>
      <input
        id={id}
        data-testid={id}
        type="number"
        min={min}
        step="1"
        value={value}
        onChange={(e) => {
          editedRef.current = true;
          setValue(e.target.value);
        }}
        className="w-32 rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-2 text-sm"
      />
      <p className="text-xs text-slate-500 dark:text-slate-400">{help}</p>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex justify-end">
        <button
          type="submit"
          disabled={saving || !valid}
          className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
        >
          {saving ? "Saving..." : "Save"}
        </button>
      </div>
    </form>
  );
}

// Config-page editor for the waiting-alert, long-running-task and Copilot-review-timeout thresholds (logged-in users only).
export default function AlertThresholdsEditor() {
  return (
    <div className="space-y-4">
      <ThresholdForm
        id="settings-waiting-alert-minutes"
        label="Waiting alert (minutes)"
        help="How long a task may wait before an alert is raised. Must be at least 1; the default is 60."
        defaultValue="60"
        field="waitingAlertMinutes"
        load={getWaitingAlertMinutes}
        save={saveWaitingAlertMinutes}
        className="space-y-2"
      />
      <ThresholdForm
        id="settings-stuck-task-minutes"
        label="Long-running task threshold (minutes)"
        help="A task running longer than this is flagged as taking a long time. Must be at least 1; the default is 10."
        defaultValue="10"
        field="stuckTaskMinutes"
        load={getStuckTaskMinutes}
        save={saveStuckTaskMinutes}
        className="space-y-2 border-t border-slate-200 dark:border-slate-700 pt-3"
      />
      <ThresholdForm
        id="settings-copilot-review-timeout-minutes"
        label="Copilot review timeout (minutes)"
        help="If Copilot has not reviewed or commented on a sub-task pull request after it has been In Review this long, the agent merges it anyway (builds must still be green) and comments on the sub-task and its parent. 0 turns this off; the default is 15."
        min={0}
        defaultValue="15"
        field="copilotReviewTimeoutMinutes"
        load={getCopilotReviewTimeoutMinutes}
        save={saveCopilotReviewTimeoutMinutes}
        className="space-y-2 border-t border-slate-200 dark:border-slate-700 pt-3"
      />
    </div>
  );
}
