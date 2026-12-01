import { useRef, useState } from "react";
import { request } from "./TaskEditor.jsx";

// Edits the Jira summary and description of an AI task. The description is saved as plain text,
// so rich Jira formatting (lists, code blocks, links, headings) is lost. task.description comes from the
// active-task list, which drops empty lines, so blank paragraphs are also lost on save. Keeping them needs a
// backend change (ActiveAiTaskService.ReadDescription); this component has no access to the original.
export default function TaskEditPanel({ task, onClose, onSaved }) {
  const [summary, setSummary] = useState(task.summary ?? "");
  const [description, setDescription] = useState(task.description ?? "");
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const inFlight = useRef(false);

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
      <p className="text-xs text-slate-500 dark:text-slate-400">
        The description is saved as plain text; rich formatting in Jira (lists, code blocks, links) and blank
        lines between paragraphs are lost.
      </p>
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
