import { useEffect, useRef, useState } from "react";
import { createProject, updateProject } from "./agentApi.js";

const KEY_PATTERN = /^[A-Z][A-Z0-9_]{0,63}$/;
const MAX_URL_LENGTH = 2048;
// Matches the server's MaxWebsiteUrlLength.
const MAX_WEBSITE_URL_LENGTH = 512;

// Client-side check matching the server rules. Returns an error message or null.
function validateProject(key, jiraKey, url, websiteUrl) {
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
  const site = (websiteUrl ?? "").trim();
  if (site !== "") {
    let parsedSite = null;
    try {
      parsedSite = new URL(site);
    } catch {
      // handled below
    }
    if (
      !parsedSite ||
      (parsedSite.protocol !== "https:" && parsedSite.protocol !== "http:") ||
      parsedSite.username ||
      parsedSite.password ||
      !parsedSite.hostname ||
      /\s/.test(site) ||
      site.length > MAX_WEBSITE_URL_LENGTH
    ) {
      return "The website URL must be empty or an absolute http:// or https:// URL without credentials.";
    }
  }
  return null;
}

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";

// Modal overlay around the project form. A native <dialog> opened with showModal()
// renders in the top layer, makes the page inert, traps focus and restores focus
// to the opener when closed.
function DialogShell({ project, onCancel, children }) {
  const ref = useRef(null);
  const titleId = "project-editor-title";

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return undefined;
    if (!dialog.open) dialog.showModal();
    dialog.querySelector("#project-key-input")?.focus();
    return () => {
      if (dialog.open) dialog.close();
    };
  }, []);

  return (
    <dialog
      ref={ref}
      data-testid="project-editor-dialog"
      aria-labelledby={titleId}
      onCancel={(e) => {
        e.preventDefault();
        onCancel();
      }}
      onClick={(e) => {
        if (e.target === ref.current) onCancel();
      }}
      className="m-auto w-full max-w-lg max-h-[90vh] overflow-y-auto rounded-lg bg-white p-0 text-inherit shadow-xl backdrop:bg-black/30 dark:bg-slate-800 dark:text-slate-100"
    >
      <div className="p-4">
        <div className="mb-3 flex items-center justify-between gap-2">
          <h2 id={titleId} className="text-lg font-semibold">
            {project ? `Edit ${project.projectKey}` : "Add project"}
          </h2>
          <button type="button" aria-label="Close project editor" onClick={onCancel} className="rounded border px-2 py-0.5 text-sm">
            ×
          </button>
        </div>
        {children}
      </div>
    </dialog>
  );
}

function ProjectForm({ project, saving, setSaving, onSaved, onCancel }) {
  const [key, setKey] = useState(project?.projectKey ?? "");
  const [jiraKey, setJiraKey] = useState(project?.jiraProjectKey ?? "");
  const [url, setUrl] = useState(project?.targetRepositoryUrl ?? "");
  const [websiteUrl, setWebsiteUrl] = useState(project?.websiteUrl ?? "");
  const [autoMerge, setAutoMerge] = useState(project?.autoMerge === true);
  const [reviewEnabled, setReviewEnabled] = useState(project ? project.reviewEnabled !== false : true);
  const [subTaskReviewEnabled, setSubTaskReviewEnabled] = useState(project?.subTaskReviewEnabled === true && project.reviewEnabled !== false);
  const [error, setError] = useState(null);

  const originalKey = project?.projectKey;
  const newKey = key.trim().toUpperCase();
  const renameWarning =
    originalKey && newKey && newKey !== originalKey
      ? `Renaming changes all task keys (${originalKey}-n becomes ${newKey}-n). Git branches, pull requests and text in comments keep the old key. The system must be paused and no tasks may be running.`
      : null;

  async function submit(event) {
    event.preventDefault();
    if (saving) return;
    const problem = validateProject(key, jiraKey, url, websiteUrl);
    if (problem) {
      setError(problem);
      return;
    }
    setSaving(true);
    setError(null);
    try {
      if (project) {
        await updateProject(project.id, key.trim(), jiraKey.trim(), url.trim(), autoMerge, websiteUrl.trim(), reviewEnabled, subTaskReviewEnabled);
      } else {
        await createProject(key.trim(), jiraKey.trim(), url.trim(), autoMerge, websiteUrl.trim(), reviewEnabled, subTaskReviewEnabled);
      }
      onSaved();
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={submit} noValidate className="space-y-1" data-testid="project-form">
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
          onChange={(e) => {
            setReviewEnabled(e.target.checked);
            if (!e.target.checked) setSubTaskReviewEnabled(false);
          }}
        />
        GitHub review required for automerge (main task)
      </label>
      <label className="flex items-center gap-1 text-xs font-semibold" htmlFor="project-subtask-review-enabled-input">
        <input
          id="project-subtask-review-enabled-input"
          type="checkbox"
          checked={subTaskReviewEnabled}
          disabled={!reviewEnabled}
          onChange={(e) => setSubTaskReviewEnabled(e.target.checked)}
        />
        GitHub review blocks merge (sub task)
      </label>
      <div className="flex gap-2">
        <button type="submit" disabled={saving} className={buttonClass}>
          {project ? "Save project" : "Add project"}
        </button>
        <button type="button" disabled={saving} className={buttonClass} onClick={onCancel}>
          Cancel
        </button>
      </div>
      {error && (
        <p role="alert" className="mt-1 text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
    </form>
  );
}

// Props: open (bool), project (project being edited, or null to add),
// onSaved (called with no arguments after a successful save), onCancel.
export default function ProjectEditorDialog({ open, project = null, onSaved, onCancel }) {
  const [saving, setSaving] = useState(false);
  if (!open) return null;
  const cancel = () => {
    if (!saving) onCancel();
  };
  return (
    <DialogShell project={project} onCancel={cancel}>
      <ProjectForm
        key={project?.id ?? "new"}
        project={project}
        saving={saving}
        setSaving={setSaving}
        onSaved={onSaved}
        onCancel={cancel}
      />
    </DialogShell>
  );
}
