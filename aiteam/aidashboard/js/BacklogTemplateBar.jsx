import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { useProjectSelection } from "./useProjectSelection.jsx";
import { useTaskTemplates } from "./useTaskTemplates.js";

const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";
const selectClass = "rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-0.5 text-xs";

// Modal native <dialog> (opened with showModal(), like AgentEditorDialog) to pick the project for a template task.
function ProjectDialog({ template, projectKeys, creating, error, onCreate, onClose }) {
  const ref = useRef(null);
  const [chosen, setChosen] = useState(projectKeys[0]);
  const projectKey = projectKeys.includes(chosen) ? chosen : projectKeys[0];

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return undefined;
    if (!dialog.open && typeof dialog.showModal === "function") dialog.showModal();
    return () => {
      if (dialog.open && typeof dialog.close === "function") dialog.close();
    };
  }, []);

  return (
    <dialog
      ref={ref}
      open={typeof HTMLDialogElement !== "undefined" && typeof HTMLDialogElement.prototype.showModal === "function" ? undefined : true}
      data-testid="backlog-template-dialog"
      aria-labelledby="backlog-template-dialog-title"
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClick={(e) => {
        if (e.target === ref.current) onClose();
      }}
      className="m-auto w-full max-w-sm rounded-lg bg-white p-0 text-inherit shadow-xl backdrop:bg-black/30 dark:bg-slate-800 dark:text-slate-100"
    >
      <div className="flex flex-col gap-3 p-4">
        <div className="flex items-center justify-between gap-2">
          <h2 id="backlog-template-dialog-title" className="text-sm font-semibold">
            Create task from {template.name}
          </h2>
          <button type="button" aria-label="Close" className={buttonClass} onClick={onClose}>
            ×
          </button>
        </div>
        <select
          aria-label="Project"
          data-testid="backlog-template-project"
          value={projectKey}
          className={selectClass}
          onChange={(e) => setChosen(e.target.value)}
        >
          {projectKeys.map((key) => (
            <option key={key} value={key}>
              {key}
            </option>
          ))}
        </select>
        {error && (
          <p role="alert" className="text-xs text-red-600 dark:text-red-400">
            {error}
          </p>
        )}
        <div className="flex justify-end gap-1">
          <button type="button" className={buttonClass} onClick={onClose}>
            Cancel
          </button>
          <button
            type="button"
            data-testid="backlog-template-dialog-create"
            disabled={creating}
            className={buttonClass}
            onClick={() => onCreate(projectKey)}
          >
            Create
          </button>
        </div>
      </div>
    </dialog>
  );
}

// Template dropdown and Create button under the Backlog heading (DFAI-658).
export default function BacklogTemplateBar({ onCreated }) {
  const { canEdit } = useAuth();
  const { selected } = useProjectSelection();
  const { templates, createFromTemplate } = useTaskTemplates();
  const [templateId, setTemplateId] = useState(null);
  const [creating, setCreating] = useState(false);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const [dialogOpen, setDialogOpen] = useState(false);

  if (selected.length === 0 || !canEdit || templates.length === 0) return null;

  const template = templates.find((t) => String(t.id) === String(templateId)) ?? templates[0];

  async function create(projectKey, inDialog) {
    setCreating(true);
    setStatus("");
    setError("");
    try {
      const task = await createFromTemplate(template, projectKey);
      setStatus(`Created ${task.key}`);
      if (inDialog) setDialogOpen(false);
      onCreated?.();
    } catch (e) {
      setError(e?.message || "Could not create the task");
    } finally {
      setCreating(false);
    }
  }

  const closeDialog = () => {
    setDialogOpen(false);
    setError("");
  };

  return (
    <div
      data-testid="backlog-template-bar"
      className="rounded-lg bg-white p-3 shadow dark:bg-slate-800"
    >
      <div className="flex flex-wrap items-center gap-1">
        <label htmlFor="backlog-template-select" className="text-xs">
          Templates:
        </label>
        <select
          id="backlog-template-select"
          data-testid="backlog-template-select"
          value={template.id}
          className={selectClass}
          onChange={(e) => setTemplateId(e.target.value)}
        >
          {templates.map((t) => (
            <option key={t.id} value={t.id}>
              {t.name}
            </option>
          ))}
        </select>
        <button
          type="button"
          data-testid="backlog-template-create"
          disabled={creating}
          className={buttonClass}
          onClick={() => {
            if (selected.length === 1) {
              create(selected[0], false);
            } else {
              setStatus("");
              setError("");
              setDialogOpen(true);
            }
          }}
        >
          Create Task
        </button>
        {status && (
          <span data-testid="backlog-template-status" className="text-xs">
            {status}
          </span>
        )}
      </div>
      {error && !dialogOpen && (
        <p role="alert" className="text-xs text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {dialogOpen && selected.length > 1 && (
        <ProjectDialog
          template={template}
          projectKeys={selected}
          creating={creating}
          error={error}
          onCreate={(key) => create(key, true)}
          onClose={closeDialog}
        />
      )}
    </div>
  );
}
