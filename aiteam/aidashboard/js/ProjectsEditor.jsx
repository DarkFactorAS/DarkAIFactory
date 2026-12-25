import { useCallback, useEffect, useState } from "react";
import {
  PROJECTS_CHANGED_EVENT,
  deleteProject,
  getProjects,
} from "./agentApi.js";
import ProjectEditorDialog from "./ProjectEditorDialog.jsx";
import { useTaskTemplates } from "./useTaskTemplates.js";

const KEY_PATTERN = /^[A-Z][A-Z0-9_]{0,63}$/;
const MAX_URL_LENGTH = 2048;

// Client-side check matching the server rules. Returns an error message or null.
export function validateProject(key, jiraKey, url) {
  if (!KEY_PATTERN.test(key.trim().toUpperCase())) {
    return "The project key must start with a letter and contain only letters, digits and underscores.";
  }
  const jira = (jiraKey ?? "").trim();
  if (jira !== "" && !KEY_PATTERN.test(jira.toUpperCase())) {
    return "The Jira key must be empty or start with a letter and contain only letters, digits and underscores.";
  }
  const trimmed = url.trim();
  let parsed = null;
  try {
    parsed = new URL(trimmed);
  } catch {
    // handled below
  }
  if (
    !parsed ||
    parsed.protocol !== "https:" ||
    parsed.username ||
    parsed.password ||
    !parsed.hostname ||
    /\s/.test(trimmed) ||
    trimmed.length > MAX_URL_LENGTH
  ) {
    return "The repository URL must be an absolute https:// URL without credentials.";
  }
  return null;
}

const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";

// Lists, adds, edits and removes rows of manager_projects. Read-only unless canEdit.
export default function ProjectsEditor({ canEdit }) {
  const [projects, setProjects] = useState([]);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  const [dialogOpen, setDialogOpen] = useState(false);
  const [dialogProject, setDialogProject] = useState(null);
  const [confirmingId, setConfirmingId] = useState(null);
  const { templates, createFromTemplate: createTask } = useTaskTemplates();
  const [selectedTemplates, setSelectedTemplates] = useState({});
  const [creatingId, setCreatingId] = useState(null);
  const [createdStatus, setCreatedStatus] = useState({});

  // The selected template of a project; falls back to the first one when it no longer exists.
  function selectedTemplate(project) {
    return templates.find((t) => t.id === selectedTemplates[project.id]) ?? templates[0];
  }

  async function createFromTemplate(project) {
    const template = selectedTemplate(project);
    if (!template || creatingId !== null) return;
    setCreatingId(project.id);
    setError(null);
    setCreatedStatus((prev) => ({ ...prev, [project.id]: null }));
    try {
      const task = await createTask(template, project.projectKey);
      setCreatedStatus((prev) => ({ ...prev, [project.id]: `Created ${task.key}` }));
    } catch (e) {
      setError(e.message);
    } finally {
      setCreatingId(null);
    }
  }

  const load = useCallback(() => {
    getProjects()
      .then((data) => setProjects(Array.isArray(data) ? data : []))
      .catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  async function run(action) {
    setBusy(true);
    setError(null);
    try {
      await action();
      load();
      window.dispatchEvent(new Event(PROJECTS_CHANGED_EVENT));
      return true;
    } catch (e) {
      setError(e.message);
      return false;
    } finally {
      setBusy(false);
    }
  }

  function closeDialog() {
    setDialogOpen(false);
    setDialogProject(null);
  }

  function handleSaved() {
    closeDialog();
    load();
    window.dispatchEvent(new Event(PROJECTS_CHANGED_EVENT));
  }

  function startEdit(project) {
    setDialogProject(project);
    setDialogOpen(true);
    setConfirmingId(null);
    setError(null);
  }

  return (
    <div data-testid="projects-editor">
      <h3 className="mb-1 text-sm font-semibold">Projects</h3>
      {projects.length === 0 ? (
        <p className="text-xs text-slate-500 dark:text-slate-400">No projects configured.</p>
      ) : (
        <ul className="space-y-1">
          {projects.map((project) => (
            <li key={project.id} className="rounded border border-slate-200 dark:border-slate-700 p-2 text-sm">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="min-w-0">
                  <span className="font-semibold">{project.projectKey}</span>
                  {project.jiraProjectKey && (
                    <div className="text-xs text-slate-500 dark:text-slate-400">Jira key: {project.jiraProjectKey}</div>
                  )}
                  <div className="break-all text-xs text-slate-500 dark:text-slate-400">
                    {project.targetRepositoryUrl}
                  </div>
                  {project.websiteUrl && (
                    <div className="break-all text-xs text-slate-500 dark:text-slate-400">
                      Website: {project.websiteUrl}
                    </div>
                  )}
                  <div className="text-xs text-slate-500 dark:text-slate-400">
                    Auto merge: {project.autoMerge ? "on" : "off"} · Review: main {project.reviewEnabled !== false ? "on" : "off"} · sub {project.subTaskReviewEnabled === true ? "on" : "off"}
                  </div>
                </div>
                {canEdit && (
                  <div className="flex items-center gap-1">
                    {confirmingId === project.id ? (
                      <>
                        <span className="text-xs">Remove {project.projectKey}? Its tasks and agent project assignments are removed too.</span>
                        <button
                          type="button"
                          disabled={busy}
                          className={buttonClass}
                          onClick={async () => {
                            await run(() => deleteProject(project.id));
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
                          aria-label={`Edit ${project.projectKey}`}
                          onClick={() => startEdit(project)}
                        >
                          Edit
                        </button>
                        <button
                          type="button"
                          disabled={busy}
                          className={buttonClass}
                          aria-label={`Remove ${project.projectKey}`}
                          onClick={() => {
                            setConfirmingId(project.id);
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
              {canEdit && templates.length > 0 && (
                <div className="mt-1 flex flex-wrap items-center gap-1">
                  <select
                    aria-label={`Template for ${project.projectKey}`}
                    value={selectedTemplate(project).id}
                    className="rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-0.5 text-xs"
                    onChange={(e) => {
                      const id = templates.find((t) => String(t.id) === e.target.value)?.id;
                      setSelectedTemplates((prev) => ({ ...prev, [project.id]: id }));
                    }}
                  >
                    {templates.map((t) => (
                      <option key={t.id} value={t.id}>
                        {t.name}
                      </option>
                    ))}
                  </select>
                  <button
                    type="button"
                    disabled={creatingId !== null}
                    className={buttonClass}
                    aria-label={`Create task from template for ${project.projectKey}`}
                    onClick={() => createFromTemplate(project)}
                  >
                    Create task
                  </button>
                  {createdStatus[project.id] && <span className="text-xs">{createdStatus[project.id]}</span>}
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      {canEdit && (
        <button
          type="button"
          data-testid="add-project-tile"
          disabled={busy}
          className="mt-2 flex w-full items-center justify-center rounded border-2 border-dashed border-slate-300 p-3 text-sm text-slate-500 hover:border-slate-400 hover:text-slate-700 disabled:opacity-50 dark:border-slate-600 dark:text-slate-400 dark:hover:border-slate-500 dark:hover:text-slate-200"
          onClick={() => {
            setDialogProject(null);
            setDialogOpen(true);
            setError(null);
          }}
        >
          + Add Project
        </button>
      )}
      {canEdit && (
        <ProjectEditorDialog open={dialogOpen} project={dialogProject} onCancel={closeDialog} onSaved={handleSaved} />
      )}
      {error && (
        <p role="alert" className="mt-1 text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
    </div>
  );
}
