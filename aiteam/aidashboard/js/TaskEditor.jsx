import { useEffect, useRef, useState } from "react";
import { apiFetch, useAuth } from "./auth.jsx";
import MicButton from "./MicButton.jsx";
import { DEFAULT_NEW_TASK_MODE, NEW_TASK_MODES, SPARRING_MODE, newTaskBody, newTaskMode } from "./newTaskMode.js";
import { useProjectSelection } from "./useProjectSelection.jsx";

export const PROJECT_KEY_STORAGE_KEY = "aidashboard.projectKey";

function readStoredProjectKey() {
  try {
    return window.localStorage.getItem(PROJECT_KEY_STORAGE_KEY) || null;
  } catch {
    return null;
  }
}

function storeProjectKey(key) {
  try {
    window.localStorage.setItem(PROJECT_KEY_STORAGE_KEY, key);
  } catch {
    // storage may be blocked; the choice then only lasts for this page
  }
}

async function request(url, options) {
  const response = await apiFetch(url, {
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
  return response.status === 204 ? null : response.json();
}

function TaskForm({ initial, submitLabel, onSubmit, onCancel, projectKeys = [], defaultProjectKey = null }) {
  const [title, setTitle] = useState(initial?.title ?? "");
  const [description, setDescription] = useState(initial?.description ?? "");
  const [chosenProject, setChosenProject] = useState(readStoredProjectKey);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const creating = !initial;
  // Fall back to the default when nothing (or a key that has vanished from the list) is chosen.
  const projectKey =
    chosenProject && projectKeys.includes(chosenProject) ? chosenProject : defaultProjectKey ?? projectKeys[0] ?? null;

  async function handleSubmit(event) {
    event.preventDefault();
    setSaving(true);
    setError(null);
    try {
      await onSubmit(creating ? { projectKey, title, description } : { title, description });
      if (!initial) {
        setTitle("");
        setDescription("");
      }
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={handleSubmit} className="space-y-2">
      {creating && projectKeys.length > 1 && (
        <select
          aria-label="Project"
          data-testid="task-project-select"
          className="w-full rounded border border-slate-300 dark:border-slate-600 bg-white dark:bg-slate-800 p-2"
          value={projectKey ?? ""}
          onChange={(e) => {
            setChosenProject(e.target.value);
            storeProjectKey(e.target.value);
          }}
        >
          {projectKeys.map((key) => (
            <option key={key} value={key}>
              {key}
            </option>
          ))}
        </select>
      )}
      {creating && projectKeys.length === 1 && (
        <p data-testid="task-project-readonly" className="text-sm text-slate-600 dark:text-slate-300">
          Project: <span className="font-semibold">{projectKey}</span>
        </p>
      )}
      <input
        aria-label="Title"
        className="w-full rounded border border-slate-300 dark:border-slate-600 p-2"
        value={title}
        maxLength={255}
        onChange={(e) => setTitle(e.target.value)}
        required
      />
      <textarea
        aria-label="Description"
        className="w-full rounded border border-slate-300 dark:border-slate-600 p-2"
        rows={4}
        value={description}
        onChange={(e) => setDescription(e.target.value)}
        required
      />
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex gap-2">
        <button
          type="submit"
          disabled={saving || !title.trim() || !description.trim() || (creating && !projectKey)}
          className="rounded bg-slate-900 px-3 py-1 text-white disabled:opacity-50"
        >
          {submitLabel}
        </button>
        {onCancel && (
          <button type="button" onClick={onCancel} className="rounded border px-3 py-1">
            Cancel
          </button>
        )}
      </div>
    </form>
  );
}

// New task bar: fixed at the bottom of the board's middle column (like the prompt bar in ThorDashboard), so a task can be added
// from anywhere without opening a dialog. Without a login only a login hint is shown. Cmd/Ctrl+Enter submits.
// `focusSignal` is a counter the parent bumps (e.g. from the AI tasks panel '+' button) to put the cursor in the title field.
export function NewTaskBar({ onCreated, focusSignal }) {
  const { canEdit, openLogin } = useAuth();
  const { selected: selectedProjects } = useProjectSelection();
  const [projectKeys, setProjectKeys] = useState([]);
  const [defaultProjectKey, setDefaultProjectKey] = useState(null);
  const [chosenProject, setChosenProject] = useState(readStoredProjectKey);
  const [title, setTitle] = useState("");
  const [description, setDescription] = useState("");
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const [created, setCreated] = useState(null);
  const [expanded, setExpanded] = useState(false);
  const [mode, setMode] = useState(DEFAULT_NEW_TASK_MODE);
  const titleRef = useRef(null);
  // "Task" creates a task Planning triages; "Sparring" creates a task the Tech lead discusses until the plan is approved.
  const modeInfo = newTaskMode(mode);

  // The title input is unmounted while collapsed, so a focus request expands the bar first and records a pending focus
  // that the effect below fulfils once the input has mounted. The initial signal value is ignored so page load stays collapsed.
  const lastFocusSignal = useRef(focusSignal);
  const pendingFocus = useRef(false);
  useEffect(() => {
    if (focusSignal === lastFocusSignal.current) return;
    lastFocusSignal.current = focusSignal;
    pendingFocus.current = true;
    if (expanded) {
      titleRef.current?.focus();
      pendingFocus.current = false;
    } else {
      setExpanded(true);
    }
  }, [focusSignal]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (expanded && pendingFocus.current && titleRef.current) {
      titleRef.current.focus();
      pendingFocus.current = false;
    }
  }, [expanded]);

  const projectKey =
    chosenProject && projectKeys.includes(chosenProject) ? chosenProject : defaultProjectKey ?? projectKeys[0] ?? null;

  // The task stays single-select, but when exactly one project is toggled on in the global selector it is pre-selected.
  // The dropdown can still be changed afterwards; a new global selection pre-selects again.
  const onlySelected = selectedProjects.length === 1 ? selectedProjects[0] : null;
  // Depend on a primitive: whether the selection is available, not the projectKeys array identity, so a config refresh
  // does not reset the user's dropdown choice.
  const onlySelectedAvailable = onlySelected !== null && projectKeys.includes(onlySelected);
  useEffect(() => {
    if (onlySelectedAvailable) setChosenProject(onlySelected);
  }, [onlySelected, onlySelectedAvailable]);

  useEffect(() => {
    const loadConfig = () =>
      request("/api/tasks/config")
        .then((data) => {
          const keys = Array.isArray(data.projectKeys) ? data.projectKeys : [];
          setProjectKeys(keys);
          setDefaultProjectKey(data.projectKey ?? keys[0] ?? null);
          setError(null);
        })
        .catch((e) => setError(`Unable to load task configuration: ${e.message}`));
    loadConfig();
    // The settings overlay announces project changes so the project selector stays current.
    window.addEventListener("aidashboard:projects-changed", loadConfig);
    return () => window.removeEventListener("aidashboard:projects-changed", loadConfig);
  }, []);

  useEffect(() => {
    if (!created) return undefined;
    const timer = setTimeout(() => setCreated(null), 4000);
    return () => clearTimeout(timer);
  }, [created]);

  const canSubmit = !saving && title.trim() && description.trim() && projectKey;

  async function submit(event) {
    event?.preventDefault();
    if (!canSubmit) return;
    setSaving(true);
    setError(null);
    try {
      await request("/api/agent-tasks", {
        method: "POST",
        body: JSON.stringify(newTaskBody(mode, projectKey, title, description)),
      });
      setCreated({ title: title.trim(), sparring: mode === SPARRING_MODE });
      setTitle("");
      setDescription("");
      onCreated?.();
      titleRef.current?.focus();
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  const onKeyDown = (e) => {
    if (e.key === "Enter" && (e.metaKey || e.ctrlKey)) {
      e.preventDefault();
      submit();
    }
  };

  const field = "rounded border border-slate-300 bg-white p-2 dark:border-slate-600 dark:bg-slate-900";

  return (
    <section
      data-testid="new-task-bar"
      aria-label="New task"
      className="rounded-lg border border-slate-200 bg-white p-4 shadow-md dark:border-slate-700 dark:bg-slate-800"
    >
      {canEdit ? (
        <form onSubmit={submit} className="flex flex-col gap-2">
          {/* Speech: dictated text is appended to the description. */}
          <div className="flex items-start gap-2">
            <div className="min-w-0 flex-1">
              <MicButton onText={(text) => setDescription((d) => (d.trim() ? `${d.trimEnd()} ${text}` : text))} />
            </div>
            <button
              type="button"
              data-testid="description-expand-toggle"
              onClick={() => setExpanded((v) => !v)}
              aria-expanded={expanded}
              aria-label={expanded ? "Collapse task input" : "Expand task input"}
              title={expanded ? "Collapse task input" : "Expand task input"}
              className="inline-flex items-center rounded border border-slate-300 px-2 py-1 text-sm hover:bg-slate-100 dark:border-slate-600 dark:hover:bg-slate-700"
            >
              <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
                {expanded ? <path d="m7 20 5-5 5 5M7 4l5 5 5-5" /> : <path d="m7 15 5 5 5-5M7 9l5-5 5 5" />}
              </svg>
            </button>
          </div>
          {expanded && (
            <>
          <div className="flex flex-wrap items-center gap-2">
            <span className="text-sm font-semibold">New</span>
            <select
              aria-label="Mode"
              data-testid="new-task-mode"
              className={`${field} py-1 text-sm`}
              value={mode}
              onChange={(e) => setMode(e.target.value)}
            >
              {NEW_TASK_MODES.map((m) => (
                <option key={m.value} value={m.value}>
                  {m.label}
                </option>
              ))}
            </select>
            {projectKeys.length > 1 ? (
              <select
                aria-label="Project"
                data-testid="task-project-select"
                className={`${field} py-1 text-sm`}
                value={projectKey ?? ""}
                onChange={(e) => {
                  setChosenProject(e.target.value);
                  storeProjectKey(e.target.value);
                }}
              >
                {projectKeys.map((key) => (
                  <option key={key} value={key}>
                    {key}
                  </option>
                ))}
              </select>
            ) : (
              projectKey && (
                <span data-testid="task-project-readonly" className="text-sm text-slate-600 dark:text-slate-300">
                  {projectKey}
                </span>
              )
            )}
            <input
              ref={titleRef}
              aria-label="Title"
              placeholder="Title"
              className={`${field} min-w-[12rem] flex-1 py-1`}
              value={title}
              maxLength={255}
              onChange={(e) => setTitle(e.target.value)}
              onKeyDown={onKeyDown}
              required
            />
          </div>
          <div className="flex items-end gap-2">
            <textarea
              aria-label="Description"
              placeholder={modeInfo.placeholder}
              className={`${field} flex-1 resize-y`}
              rows={10}
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              onKeyDown={onKeyDown}
              required
            />
            <div className="flex flex-col items-end gap-1">
              <button
                type="submit"
                data-testid="create-task-button"
                disabled={!canSubmit}
                className="rounded bg-slate-900 px-3 py-2 text-white disabled:opacity-50 dark:bg-sky-600"
              >
                {saving ? "Creating..." : modeInfo.submitLabel}
              </button>
              <span className="text-xs text-slate-500 dark:text-slate-400">⌘↵ to create</span>
            </div>
          </div>
            </>
          )}
          {created && (
            <p role="status" className="text-sm text-emerald-600 dark:text-emerald-400">
              {created.sparring
                ? `Started sparring on “${created.title}”. Open the task to discuss the solution with the Tech lead.`
                : `Created “${created.title}”.`}
            </p>
          )}
          {error && (
            <p role="alert" className="text-sm text-red-600 dark:text-red-400">
              {error}
            </p>
          )}
        </form>
      ) : (
        <p data-testid="task-login-hint" className="text-sm text-slate-500 dark:text-slate-400">
          <button type="button" onClick={openLogin} className="font-semibold text-sky-700 underline dark:text-sky-400">
            Log in
          </button>{" "}
          to create and edit tasks.
        </p>
      )}
    </section>
  );
}

export { request };
