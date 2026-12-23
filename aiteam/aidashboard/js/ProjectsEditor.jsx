import { useCallback, useEffect, useState } from "react";
import {
  PROJECTS_CHANGED_EVENT,
  createProject,
  deleteProject,
  getProjects,
  updateProject,
} from "./agentApi.js";
import { useTaskTemplates } from "./useTaskTemplates.js";

const KEY_PATTERN = /^[A-Z][A-Z0-9_]{0,63}$/;
const MAX_URL_LENGTH = 2048;
// Matches the server's MaxWebsiteUrlLength.
const MAX_WEBSITE_URL_LENGTH = 512;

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

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";

// Lists, adds, edits and removes rows of manager_projects. Read-only unless canEdit.
export default function ProjectsEditor({ canEdit }) {
  const [projects, setProjects] = useState([]);
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  const [editingId, setEditingId] = useState(null);
  const [confirmingId, setConfirmingId] = useState(null);
  const [key, setKey] = useState("");
  const [jiraKey, setJiraKey] = useState("");
  const [url, setUrl] = useState("");
  const [websiteUrl, setWebsiteUrl] = useState("");
  const [autoMerge, setAutoMerge] = useState(false);
  const [reviewEnabled, setReviewEnabled] = useState(true);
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

  const originalKey = editingId === null ? null : projects.find((p) => p.id === editingId)?.projectKey;
  const newKey = key.trim().toUpperCase();
  const renameWarning =
    originalKey && newKey && newKey !== originalKey
      ? `Renaming changes all task keys (${originalKey}-n becomes ${newKey}-n). Git branches, pull requests and text in comments keep the old key. The system must be paused and no tasks may be running.`
      : null;

  async function submit(event) {
    event.preventDefault();
    const problem = validateProject(key, jiraKey, url);
    if (problem) {
      setError(problem);
      return;
    }
    const wasEditing = editingId;
    const ok = await run(() =>
      wasEditing === null ? createProject(key.trim(), jiraKey.trim(), url.trim(), autoMerge, websiteUrl.trim(), reviewEnabled)
        : updateProject(wasEditing, key.trim(), jiraKey.trim(), url.trim(), autoMerge, websiteUrl.trim(), reviewEnabled),
    );
    if (ok) {
      setEditingId(null);
      setKey("");
      setJiraKey("");
      setUrl("");
      setWebsiteUrl("");
      setAutoMerge(false);
      setReviewEnabled(true);
    }
  }

  function startEdit(project) {
    setEditingId(project.id);
    setKey(project.projectKey);
    setJiraKey(project.jiraProjectKey ?? "");
    setUrl(project.targetRepositoryUrl);
    setWebsiteUrl(project.websiteUrl ?? "");
    setAutoMerge(project.autoMerge === true);
    setReviewEnabled(project.reviewEnabled !== false);
    setConfirmingId(null);
    setError(null);
  }

  function cancelEdit() {
    setEditingId(null);
    setKey("");
    setJiraKey("");
    setUrl("");
    setWebsiteUrl("");
    setAutoMerge(false);
    setReviewEnabled(true);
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
                    Auto merge: {project.autoMerge ? "on" : "off"} · Review: {project.reviewEnabled !== false ? "on" : "off"}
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
        <form onSubmit={submit} className="mt-2 space-y-1" data-testid="project-form">
          <label className="block text-xs font-semibold" htmlFor="project-key-input">
            Project key
          </label>
          <input
            id="project-key-input"
            value={key}
            maxLength={64}
            onChange={(e) => setKey(e.target.value)}
            className={inputClass}
            placeholder="ABC"
          />
          {renameWarning && (
            <p className="text-xs text-amber-700 dark:text-amber-400" data-testid="rename-warning">
              {renameWarning}
            </p>
          )}
          <label className="block text-xs font-semibold" htmlFor="project-jira-key-input">
            Jira key
          </label>
          <input
            id="project-jira-key-input"
            value={jiraKey}
            maxLength={255}
            onChange={(e) => setJiraKey(e.target.value)}
            className={inputClass}
            placeholder="Optional"
          />
          <label className="block text-xs font-semibold" htmlFor="project-url-input">
            Repository URL
          </label>
          <input
            id="project-url-input"
            value={url}
            maxLength={MAX_URL_LENGTH}
            onChange={(e) => setUrl(e.target.value)}
            className={inputClass}
            placeholder="https://github.com/org/repo.git"
          />
          <label className="block text-xs font-semibold" htmlFor="project-website-url-input">
            Website URL
          </label>
          <input
            id="project-website-url-input"
            type="url"
            value={websiteUrl}
            maxLength={MAX_WEBSITE_URL_LENGTH}
            onChange={(e) => setWebsiteUrl(e.target.value)}
            className={inputClass}
            placeholder="https://example.com"
          />
          <label className="flex items-center gap-1 text-xs font-semibold" htmlFor="project-auto-merge-input">
            <input
              id="project-auto-merge-input"
              type="checkbox"
              checked={autoMerge}
              onChange={(e) => setAutoMerge(e.target.checked)}
            />
            Auto merge
          </label>
          <label className="flex items-center gap-1 text-xs font-semibold" htmlFor="project-review-enabled-input">
            <input
              id="project-review-enabled-input"
              type="checkbox"
              checked={reviewEnabled}
              onChange={(e) => setReviewEnabled(e.target.checked)}
            />
            GitHub review blocks merge
          </label>
          <div className="flex gap-2">
            <button type="submit" disabled={busy} className={buttonClass}>
              {editingId === null ? "Add project" : "Save project"}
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
