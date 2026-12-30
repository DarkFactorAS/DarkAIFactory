import { useEffect, useState } from "react";
import useApiData from "./useApiData.js";
import { useAuth } from "./auth.jsx";
import { POLL_INTERVAL_MS, connectJiraIssue, importJiraIssue, jiraIssueUrl } from "./agentApi.js";
import { request } from "./TaskEditor.jsx";
import { shouldHideJiraPanel } from "./jiraPanelVisibility.js";
import { filterVisibleIssues, isConnectCandidate, jiraIssuesUrl, jiraProjectOf } from "./jiraIssueFilter.js";

export { jiraProjectOf };
import { useProjectSelection } from "./useProjectSelection.jsx";
import WidgetDragHandle from "./WidgetDragHandle.jsx";
import useIsNarrow from "./useIsNarrow.js";

export const JIRA_PANEL_COLLAPSED_STORAGE_KEY = "aidashboard.jiraIssuesCollapsed";

// Collapsed by default: only an explicit "false" (the user expanded it) shows the list.
function readStoredCollapsed() {
  try {
    return window.localStorage.getItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY) !== "false";
  } catch {
    return true;
  }
}

function storeCollapsed(collapsed) {
  try {
    window.localStorage.setItem(JIRA_PANEL_COLLAPSED_STORAGE_KEY, String(collapsed));
  } catch {
    // storage may be blocked; the collapse state then only lasts for this page
  }
}

// The Jira site's base URL from /api/tasks/config, loaded once per page; null when Jira is not configured.
let jiraBaseUrlPromise = null;
export function useJiraBaseUrl() {
  const [baseUrl, setBaseUrl] = useState(null);
  useEffect(() => {
    jiraBaseUrlPromise ??= request("/api/tasks/config")
      .then((data) => data.jiraBaseUrl ?? null)
      .catch(() => {
        jiraBaseUrlPromise = null;
        return null;
      });
    let active = true;
    jiraBaseUrlPromise.then((url) => active && setBaseUrl(url));
    return () => {
      active = false;
    };
  }, []);
  return baseUrl;
}

// Small badge that opens the Jira issue in a new tab. Renders nothing without a key or without Jira.
export function JiraLink({ baseUrl, jiraKey, className = "" }) {
  const url = jiraIssueUrl(baseUrl, jiraKey);
  if (!url) return null;
  return (
    <a
      href={url}
      target="_blank"
      rel="noopener noreferrer"
      data-testid="jira-link"
      title={`Open ${jiraKey} in Jira`}
      onClick={(e) => e.stopPropagation()}
      className={
        "inline-flex items-center gap-1 rounded bg-sky-100 px-1.5 py-0.5 text-xs font-semibold text-sky-800 hover:underline " +
        "dark:bg-sky-900/50 dark:text-sky-200 " +
        className
      }
    >
      Jira {jiraKey}
    </a>
  );
}

// Board panel with the open Jira issues of the configured projects (only when Jira is configured). Each issue shows the
// AI task it is connected to; logged-in users can import an unconnected issue as a new AI task or connect it to an
// existing AI task that has no Jira issue yet.
export default function JiraIssuesPanel({ tasksVersion, onChanged }) {
  const { canEdit } = useAuth();
  const isNarrow = useIsNarrow();
  const { projects, isSelected } = useProjectSelection();
  const hidden = projects.filter((k) => !isSelected(k));
  const state = useApiData(jiraIssuesUrl(hidden), { pollMs: POLL_INTERVAL_MS });
  const [unlinkedTasks, setUnlinkedTasks] = useState([]);
  const [busy, setBusy] = useState(null);
  const [errors, setErrors] = useState({});
  const [choice, setChoice] = useState({});
  // The list is hidden rather than unmounted, so a chosen "Connect to" task survives a collapse.
  const [collapsed, setCollapsed] = useState(readStoredCollapsed);
  // On narrow screens the list stays locked collapsed; the saved state is left untouched.
  const effectiveCollapsed = isNarrow || collapsed;
  const toggleCollapsed = () => {
    if (isNarrow) return;
    const next = !collapsed;
    setCollapsed(next);
    storeCollapsed(next);
  };
  const enabled = state.data?.enabled === true;

  useEffect(() => {
    if (tasksVersion > 0) state.reload();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tasksVersion]);

  // AI tasks that can still be connected: no Jira issue yet and not done.
  useEffect(() => {
    if (!enabled || !canEdit) return;
    Promise.all([request("/api/agent-tasks"), request("/api/tasks/config")])
      .then(([tasks, config]) => {
        const done = new Set((config.steps ?? []).filter((s) => s.category === "Done").map((s) => s.key));
        setUnlinkedTasks(tasks.filter((t) => !t.jiraKey && !done.has(t.step)));
      })
      .catch(() => setUnlinkedTasks([]));
  }, [enabled, canEdit, state.data]);

  const allIssues = state.data?.issues ?? [];
  const issues = filterVisibleIssues(allIssues, isSelected);

  // Hidden when Jira is off, or when nothing is left to show (no open issues, or all filtered out by the project selection).
  if (shouldHideJiraPanel(state.data, state.error, issues.length)) return null;

  const run = async (jiraKey, action) => {
    setBusy(jiraKey);
    setErrors((prev) => ({ ...prev, [jiraKey]: null }));
    try {
      await action();
      state.reload();
      onChanged?.();
    } catch (err) {
      setErrors((prev) => ({ ...prev, [jiraKey]: err.message || "Request failed" }));
    } finally {
      setBusy(null);
    }
  };

  return (
    <section data-testid="jira-issues-panel" className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
      <div className="mb-1 flex items-center gap-1">
        <WidgetDragHandle />
        <h2 className="text-lg font-semibold">
          Jira issues ({issues.length === allIssues.length ? allIssues.length : `${issues.length} of ${allIssues.length}`})
        </h2>
        <button
          type="button"
          onClick={toggleCollapsed}
          aria-expanded={!effectiveCollapsed}
          aria-controls="jira-issues-body"
          aria-label={effectiveCollapsed ? "Expand Jira issues" : "Collapse Jira issues"}
          data-testid="jira-issues-toggle"
          disabled={isNarrow}
          title={isNarrow ? "Expand on a wider screen" : undefined}
          className="ml-auto rounded p-1 text-slate-600 hover:bg-slate-200 disabled:cursor-not-allowed disabled:opacity-50 dark:text-slate-300 dark:hover:bg-slate-700"
        >
          <svg
            viewBox="0 0 20 20"
            width="16"
            height="16"
            fill="none"
            stroke="currentColor"
            strokeWidth="2"
            aria-hidden="true"
            className={`transition-transform ${effectiveCollapsed ? "" : "rotate-180"}`}
          >
            <path d="M5 8l5 5 5-5" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
        </button>
      </div>
      <div id="jira-issues-body" data-testid="jira-issues-body" hidden={effectiveCollapsed}>
      <p className="mb-3 text-xs text-slate-500 dark:text-slate-400">
        Open Jira issues that have no AI task yet.
      </p>
      {state.error && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          Unable to load Jira issues: {state.error}
        </p>
      )}
      <ul className="space-y-2">
        {issues.map((issue) => {
          const candidates = unlinkedTasks.filter((t) => isConnectCandidate(t, issue));
          return (
            <li
              key={issue.key}
              data-testid="jira-issue"
              className="rounded border-2 border-dotted border-slate-300 p-2 text-sm dark:border-slate-600"
            >
              <div className="flex flex-wrap items-center justify-between gap-2">
                <a href={issue.url} target="_blank" rel="noopener noreferrer" className="font-semibold text-sky-700 hover:underline dark:text-sky-400">
                  {issue.key}
                </a>
                <span className="rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-600 dark:bg-slate-700 dark:text-slate-300">
                  {issue.status}
                </span>
              </div>
              <p className="mt-1 break-words text-slate-700 dark:text-slate-200">{issue.summary}</p>
              {issue.task ? (
                <p data-testid="jira-issue-task" className="mt-1 text-xs text-slate-600 dark:text-slate-300">
                  AI task <span className="font-semibold">{issue.task.key}</span> · {issue.task.stepName}
                </p>
              ) : (
                <div className="mt-2 flex flex-wrap items-center gap-2">
                  <span className="text-xs text-slate-500 dark:text-slate-400">No AI task</span>
                  {canEdit && (
                    <>
                      <button
                        type="button"
                        data-testid="jira-import-button"
                        disabled={busy === issue.key}
                        onClick={() => run(issue.key, () => importJiraIssue(issue.key))}
                        className="rounded bg-blue-600 px-2 py-0.5 text-xs text-white hover:bg-blue-700 disabled:opacity-50 dark:bg-blue-700"
                      >
                        {busy === issue.key ? "Working..." : "Import as AI task"}
                      </button>
                      {candidates.length > 0 && (
                        <>
                          <select
                            aria-label={`AI task to connect to ${issue.key}`}
                            data-testid="jira-connect-select"
                            value={choice[issue.key] ?? ""}
                            onChange={(e) => setChoice((prev) => ({ ...prev, [issue.key]: e.target.value }))}
                            className="max-w-[12rem] rounded border border-slate-300 bg-white px-1 py-0.5 text-xs dark:border-slate-600 dark:bg-slate-900"
                          >
                            <option value="">Connect to AI task...</option>
                            {candidates.map((t) => (
                              <option key={t.key} value={t.key}>
                                {t.key}: {t.title}
                              </option>
                            ))}
                          </select>
                          <button
                            type="button"
                            data-testid="jira-connect-button"
                            disabled={!choice[issue.key] || busy === issue.key}
                            onClick={() => run(issue.key, () => connectJiraIssue(issue.key, choice[issue.key]))}
                            className="rounded border border-slate-300 px-2 py-0.5 text-xs disabled:opacity-50 dark:border-slate-600"
                          >
                            Connect
                          </button>
                        </>
                      )}
                    </>
                  )}
                </div>
              )}
              {errors[issue.key] && (
                <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                  {errors[issue.key]}
                </p>
              )}
            </li>
          );
        })}
      </ul>
      </div>
    </section>
  );
}
