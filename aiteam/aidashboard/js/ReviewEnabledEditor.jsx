import { useEffect, useRef, useState } from "react";
import { getReviewEnabled, saveReviewEnabled } from "./agentApi.js";

// Config-page editor for the global GitHub review gate (logged-in users only). Loads the value on mount
// (a load failure keeps the default of enabled, and a late load never overwrites a change the user already made).
export default function ReviewEnabledEditor() {
  const [checked, setChecked] = useState(true);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  // Set once the user toggles the box so a late initial load does not overwrite their choice.
  const editedRef = useRef(false);

  useEffect(() => {
    let cancelled = false;
    getReviewEnabled()
      .then((body) => {
        if (!cancelled && !editedRef.current && typeof body?.reviewEnabled === "boolean") setChecked(body.reviewEnabled);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

  async function handleSave(event) {
    event.preventDefault();
    if (saving) return;
    setSaving(true);
    setError(null);
    try {
      const saved = await saveReviewEnabled(checked);
      if (typeof saved?.reviewEnabled === "boolean") setChecked(saved.reviewEnabled);
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={handleSave} className="space-y-2">
      <div className="flex items-center gap-2">
        <input
          id="settings-review-enabled"
          data-testid="settings-review-enabled"
          type="checkbox"
          checked={checked}
          disabled={saving}
          onChange={(e) => {
            editedRef.current = true;
            setChecked(e.target.checked);
          }}
          className="rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900"
        />
        <label htmlFor="settings-review-enabled" className="block text-sm font-semibold">
          GitHub review enabled
        </label>
      </div>
      <p className="text-xs text-slate-500 dark:text-slate-400">Stores the shared GitHub review setting. It is not yet used by the review agent, so it does not currently change review or merge behavior.</p>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex justify-end">
        <button
          type="submit"
          disabled={saving}
          className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
        >
          {saving ? "Saving..." : "Save"}
        </button>
      </div>
    </form>
  );
}
