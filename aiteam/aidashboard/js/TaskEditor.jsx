import { useEffect, useState } from "react";
import { apiFetch, useAuth } from "./auth.jsx";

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

export const NEW_TASK_COLLAPSED_STORAGE_KEY = "aidashboard.newTaskCollapsed";

function readStoredNewTaskCollapsed() {
  try {
    return window.localStorage.getItem(NEW_TASK_COLLAPSED_STORAGE_KEY) === "true";
  } catch {
    return false;
  }
}

function storeNewTaskCollapsed(collapsed) {
  try {
    window.localStorage.setItem(NEW_TASK_COLLAPSED_STORAGE_KEY, String(collapsed));
  } catch {
    // storage may be blocked; the collapse state then only lasts for this page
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

// Center panel: create tasks (logged-in users). Without a login only a login hint is shown.
export function NewTaskForm({ onCreated }) {
  const { canEdit, openLogin } = useAuth();
  const [projectKeys, setProjectKeys] = useState([]);
  const [projectKey, setProjectKey] = useState(null);
  const [error, setError] = useState(null);
  // The body is hidden rather than unmounted, so typed input survives a collapse.
  const [collapsed, setCollapsed] = useState(readStoredNewTaskCollapsed);

  function toggleCollapsed() {
    const next = !collapsed;
    setCollapsed(next);
    storeNewTaskCollapsed(next);
  }

  useEffect(() => {
    const loadConfig = () =>
      request("/api/tasks/config")
        .then((data) => {
          const keys = Array.isArray(data.projectKeys) ? data.projectKeys : [];
          setProjectKeys(keys);
          setProjectKey(data.projectKey ?? keys[0] ?? null);
          setError(null);
        })
        .catch((e) => setError(e.message));
    loadConfig();
    // The settings overlay announces project changes so the project selector stays current.
    window.addEventListener("aidashboard:projects-changed", loadConfig);
    return () => window.removeEventListener("aidashboard:projects-changed", loadConfig);
  }, []);

  async function create({ projectKey, title, description }) {
    if (!projectKey) throw new Error("The project configuration is not available.");
    await request("/api/agent-tasks", {
      method: "POST",
      body: JSON.stringify({ projectKey, title, description }),
    });
    onCreated?.();
  }

  return (
    <section data-testid="center-panel" className="space-y-4 rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <div className="flex items-center gap-1">
        <button
          type="button"
          onClick={toggleCollapsed}
          aria-expanded={!collapsed}
          aria-controls="new-task-body"
          aria-label={collapsed ? "Expand New task" : "Collapse New task"}
          data-testid="new-task-toggle"
          className="rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
        >
          <svg
            viewBox="0 0 20 20"
            width="16"
            height="16"
            fill="none"
            stroke="currentColor"
            strokeWidth="2"
            aria-hidden="true"
            className={`transition-transform ${collapsed ? "" : "rotate-180"}`}
          >
            <path d="M5 8l5 5 5-5" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
        </button>
        <h2 className="text-lg font-semibold">New task</h2>
      </div>
      <div id="new-task-body" data-testid="new-task-body" hidden={collapsed} className="space-y-4">
        {canEdit ? (
          <TaskForm
            submitLabel="Create task"
            onSubmit={create}
            projectKeys={projectKeys}
            defaultProjectKey={projectKey}
          />
        ) : (
          <p data-testid="task-login-hint" className="text-sm text-slate-500 dark:text-slate-400">
            <button type="button" onClick={openLogin} className="font-semibold text-sky-700 underline dark:text-sky-400">
              Log in
            </button>{" "}
            to create and edit tasks.
          </p>
        )}
        {error && (
          <p role="alert" className="text-red-600 dark:text-red-400">
            Unable to load task configuration: {error}
          </p>
        )}
      </div>
    </section>
  );
}

export { request };
