import { useEffect, useRef, useState } from "react";
import { request } from "./TaskEditor.jsx";
import { activeLabels } from "./taskLabels.js";

// Edits the summary and description of an AI task. The description is stored as plain text, exactly as typed.
export default function TaskEditPanel({ task, onClose, onSaved, onLabelsChanged }) {
  const [summary, setSummary] = useState(task.summary ?? "");
  const [description, setDescription] = useState(task.description ?? "");
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const inFlight = useRef(false);
  // Labels are derived from the (periodically refreshed) task; `hidden` only tracks labels this form removed
  // successfully but that the refreshed task may not reflect yet.
  const [hidden, setHidden] = useState(() => new Set());
  const [removing, setRemoving] = useState(() => new Set());
  const currentLabels = activeLabels(task.flags);
  const labels = currentLabels.filter((l) => !hidden.has(l));

  // Drop hidden entries once the task no longer has them, so a label re-added later is shown again.
  useEffect(() => {
    setHidden((prev) => {
      const next = new Set([...prev].filter((l) => currentLabels.includes(l)));
      return next.size === prev.size ? prev : next;
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [task.flags]);

  async function handleRemoveLabel(label) {
    setError(null);
    setRemoving((prev) => new Set(prev).add(label));
    try {
      await request(`/api/tasks/${encodeURIComponent(task.key)}/flags/${encodeURIComponent(label)}`, {
        method: "DELETE",
      });
      setHidden((prev) => new Set(prev).add(label));
      onLabelsChanged?.();
    } catch (e) {
      setError(e.message);
    } finally {
      setRemoving((prev) => {
        const next = new Set(prev);
        next.delete(label);
        return next;
      });
    }
  }

  async function handleSubmit(event) {
    event.preventDefault();
    if (inFlight.current) return;
    inFlight.current = true;
    setSaving(true);
    setError(null);
    try {
      await request(`/api/tasks/${encodeURIComponent(task.key)}`, {
        method: "PUT",
        body: JSON.stringify({ summary, description }),
      });
      onSaved();
    } catch (e) {
      setError(e.message);
      inFlight.current = false;
      setSaving(false);
    }
  }

  return (
    <form
      data-testid="ai-task-edit-form"
      onSubmit={handleSubmit}
      aria-label={`Edit ${task.key}`}
      className="mt-3 space-y-2"
    >
      <section data-testid="ai-task-edit-labels" aria-label="Labels">
        <h4 className="text-xs font-semibold uppercase text-slate-500 dark:text-slate-400">Labels</h4>
        {labels.length === 0 ? (
          <p className="text-sm text-slate-500 dark:text-slate-400">No labels</p>
        ) : (
          <ul className="mt-1 flex flex-wrap gap-1">
            {labels.map((label) => (
              <li
                key={label}
                className="rounded-full bg-slate-200 px-2 py-0.5 text-xs text-slate-800 dark:bg-slate-700 dark:text-slate-200"
              >
                {label}
                <button
                  type="button"
                  data-testid={`ai-task-edit-remove-label-${label}`}
                  aria-label={`Remove label ${label}`}
                  disabled={removing.has(label)}
                  onClick={() => handleRemoveLabel(label)}
                  className="ml-1 text-slate-500 hover:text-red-600 disabled:opacity-50 dark:text-slate-400 dark:hover:text-red-400"
                >
                  ×
                </button>
              </li>
            ))}
          </ul>
        )}
      </section>
      <input
        aria-label="Title"
        maxLength={255}
        className="w-full rounded border border-slate-300 dark:border-slate-600 p-2 text-sm"
        value={summary}
        onChange={(e) => setSummary(e.target.value)}
      />
      <textarea
        aria-label="Description"
        className="w-full rounded border border-slate-300 dark:border-slate-600 p-2 text-sm"
        rows={6}
        value={description}
        onChange={(e) => setDescription(e.target.value)}
      />
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex gap-2">
        <button
          type="submit"
          disabled={saving || !summary.trim()}
          className="rounded bg-green-600 px-3 py-1 text-sm text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700 dark:hover:bg-green-600"
        >
          {saving ? "Saving..." : "Save"}
        </button>
        <button type="button" onClick={onClose} className="rounded border px-3 py-1 text-sm">
          Cancel
        </button>
      </div>
    </form>
  );
}
