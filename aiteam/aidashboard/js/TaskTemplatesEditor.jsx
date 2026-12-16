import { useCallback, useEffect, useState } from "react";
import {
  TASK_TEMPLATES_CHANGED_EVENT,
  createTaskTemplate,
  deleteTaskTemplate,
  getTaskTemplates,
  updateTaskTemplate,
} from "./agentApi.js";
import { NEW_TASK_MODES, TASK_MODE, newTaskMode } from "./newTaskMode.js";

const MAX_NAME_LENGTH = 255;
const MAX_DESCRIPTION_LENGTH = 20000;

// Client-side check matching the server rules. Returns an error message or null.
export function validateTaskTemplate(name, description) {
  const n = name.trim();
  if (n === "" || n.length > MAX_NAME_LENGTH) {
    return `The name is required and at most ${MAX_NAME_LENGTH} characters.`;
  }
  const d = description.trim();
  if (d === "" || d.length > MAX_DESCRIPTION_LENGTH) {
    return `The description is required and at most ${MAX_DESCRIPTION_LENGTH} characters.`;
  }
  return null;
}

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";

// Lists, adds, edits and removes task templates. Read-only unless canEdit.
export default function TaskTemplatesEditor({ canEdit }) {
  const [templates, setTemplates] = useState([]);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  const [editingId, setEditingId] = useState(null);
  const [confirmingId, setConfirmingId] = useState(null);
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [mode, setMode] = useState(TASK_MODE);

  const load = useCallback(() => {
    getTaskTemplates()
      .then((data) => setTemplates(Array.isArray(data) ? data : []))
      .catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  function resetForm() {
    setEditingId(null);
    setName("");
    setDescription("");
    setMode(TASK_MODE);
  }

  async function run(action) {
    setBusy(true);
    setError(null);
    try {
      await action();
      load();
      window.dispatchEvent(new Event(TASK_TEMPLATES_CHANGED_EVENT));
      return true;
    } catch (e) {
      setError(e.message);
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function submit(event) {
    event.preventDefault();
    const problem = validateTaskTemplate(name, description);
    if (problem) {
      setError(problem);
      return;
    }
    const wasEditing = editingId;
    const ok = await run(() =>
      wasEditing === null
        ? createTaskTemplate(name.trim(), description.trim(), mode)
        : updateTaskTemplate(wasEditing, name.trim(), description.trim(), mode),
    );
    if (ok) resetForm();
  }

  function startEdit(template) {
    setEditingId(template.id);
    setName(template.name);
    setDescription(template.description);
    setMode(newTaskMode(template.mode).value);
    setConfirmingId(null);
    setError(null);
  }

  function cancelEdit() {
    resetForm();
    setError(null);
  }

  return (
    <div data-testid="task-templates-editor">
      <h3 className="mb-1 text-sm font-semibold">Task templates</h3>
      {templates.length === 0 ? (
        <p className="text-xs text-slate-500 dark:text-slate-400">No task templates configured.</p>
      ) : (
        <ul className="space-y-1">
          {templates.map((template) => (
            <li key={template.id} className="rounded border border-slate-200 dark:border-slate-700 p-2 text-sm">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="min-w-0">
                  <span className="font-semibold">{template.name}</span>
                  <div className="text-xs text-slate-500 dark:text-slate-400">{newTaskMode(template.mode).label}</div>
                </div>
                {canEdit && (
                  <div className="flex items-center gap-1">
                    {confirmingId === template.id ? (
                      <>
                        <span className="text-xs">Remove {template.name}?</span>
                        <button
                          type="button"
                          disabled={busy}
                          className={buttonClass}
                          onClick={async () => {
                            await run(() => deleteTaskTemplate(template.id));
                            setConfirmingId(null);
                          }}
                        >
                          Confirm
                        </button>
                        <button type="button" className={buttonClass} onClick={() => setConfirmingId(null)}>
                          Cancel
                        </button>
                      </>
                    ) : (
                      <>
                        <button
                          type="button"
                          disabled={busy}
                          className={buttonClass}
                          aria-label={`Edit ${template.name}`}
                          onClick={() => startEdit(template)}
                        >
                          Edit
                        </button>
                        <button
                          type="button"
                          disabled={busy}
                          className={buttonClass}
                          aria-label={`Remove ${template.name}`}
                          onClick={() => {
                            setConfirmingId(template.id);
                            setError(null);
                          }}
                        >
                          Remove
                        </button>
                      </>
                    )}
                  </div>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
      {canEdit && (
        <form onSubmit={submit} className="mt-2 space-y-1" data-testid="task-template-form">
          <label className="block text-xs font-semibold" htmlFor="task-template-name-input">
            Name
          </label>
          <input
            id="task-template-name-input"
            value={name}
            maxLength={MAX_NAME_LENGTH}
            onChange={(e) => setName(e.target.value)}
            className={inputClass}
          />
          <label className="block text-xs font-semibold" htmlFor="task-template-description-input">
            Description
          </label>
          <textarea
            id="task-template-description-input"
            value={description}
            rows={6}
            maxLength={MAX_DESCRIPTION_LENGTH}
            onChange={(e) => setDescription(e.target.value)}
            className={inputClass}
          />
          <label className="block text-xs font-semibold" htmlFor="task-template-mode-input">
            Type
          </label>
          <select
            id="task-template-mode-input"
            value={mode}
            onChange={(e) => setMode(e.target.value)}
            className={inputClass}
          >
            {NEW_TASK_MODES.map((m) => (
              <option key={m.value} value={m.value}>
                {m.label}
              </option>
            ))}
          </select>
          <div className="flex gap-2">
            <button type="submit" disabled={busy} className={buttonClass}>
              {editingId === null ? "Add template" : "Save template"}
            </button>
            {editingId !== null && (
              <button type="button" className={buttonClass} onClick={cancelEdit}>
                Cancel edit
              </button>
            )}
          </div>
        </form>
      )}
      {error && (
        <p role="alert" className="mt-1 text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
    </div>
  );
}
