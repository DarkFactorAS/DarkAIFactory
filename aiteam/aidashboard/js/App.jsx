import { Bar, BarChart, Cell, Legend, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { useCallback, useEffect, useRef, useState } from "react";
import useApiData from "./useApiData.js";
import { NewTaskForm, request } from "./TaskEditor.jsx";
import AddTextPanel from "./AddTextPanel.jsx";
import TaskEditPanel from "./TaskEditPanel.jsx";
import TaskHistory from "./TaskHistory.jsx";
import AgentSlots from "./AgentSlots.jsx";
import ModelOrbs from "./ModelOrbs.jsx";
import CompletedTasks from "./CompletedTasks.jsx";
import ActiveStatusesEditor from "./ActiveStatusesEditor.jsx";
import CardLabelsEditor from "./CardLabelsEditor.jsx";
import AiLabelsEditor from "./AiLabelsEditor.jsx";
import { AuthProvider, useAuth } from "./auth.jsx";
import LoginPage from "./LoginPage.jsx";
import ErrorIcon from "./ErrorIcon.jsx";
import { POLL_INTERVAL_MS, agentLastError, agentsWithErrorForIssue, approveTask, closeTask, errorLines, getCardLabels, listAgents, mergeTask, moveTask, retryTask, startTask, wontFixTask, workingIssueKeys } from "./agentApi.js";
import useTheme from "./useTheme.js";
import ThemeToggle from "./ThemeToggle.jsx";
import SettingsOverlay from "./SettingsOverlay.jsx";
import RulesEditor from "./RulesEditor.jsx";
import FlowEditor from "./FlowEditor.jsx";
import JiraIssuesPanel, { JiraLink } from "./JiraIssues.jsx";
import SideMenu from "./SideMenu.jsx";
import { TeamNameProvider, useTeamName } from "./useTeamName.jsx";

const CHART_TEXT = { light: "#334155", dark: "#e2e8f0" };

function tooltipStyle(resolvedTheme) {
  const dark = resolvedTheme === "dark";
  return {
    contentStyle: { backgroundColor: dark ? "#1e293b" : "#ffffff", borderColor: dark ? "#475569" : "#cbd5e1", color: CHART_TEXT[resolvedTheme] },
    itemStyle: { color: CHART_TEXT[resolvedTheme] },
    labelStyle: { color: CHART_TEXT[resolvedTheme] },
  };
}

// Reloads the given query whenever refreshKey changes (skipping the initial render).
function useReloadOn(refreshKey, reload) {
  const lastKey = useRef(refreshKey);
  useEffect(() => {
    if (lastKey.current === refreshKey) {
      return;
    }
    lastKey.current = refreshKey;
    reload();
  }, [refreshKey, reload]);
}

function Panel({ title, state, emptyText, children, actions, extra, before }) {
  const { data, loading, error } = state;
  return (
    <section className="rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <div className="mb-3 flex items-center justify-between gap-2">
        <h2 className="text-lg font-semibold">{title}</h2>
        {actions}
      </div>
      {extra}
      {before}
      {loading && <p role="status" className="text-slate-500 dark:text-slate-400">Loading...</p>}
      {error && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          Unable to load data: {error}
        </p>
      )}
      {data && data.length === 0 && <p className="text-slate-500 dark:text-slate-400">{emptyText}</p>}
      {data && data.length > 0 && children(data)}
    </section>
  );
}

const PROJECT_COLORS = ["#2563eb", "#f59e0b", "#10b981", "#ef4444", "#8b5cf6", "#06b6d4", "#ec4899", "#84cc16"];
const AI_COLORS = { ai: "#8b5cf6", nonAi: "#94a3b8" };

export function formatPercent(value, total) {
  return total > 0 ? Math.round((value / total) * 100) : 0;
}

export function legendLabel(name, value, total) {
  return `${name} (${value}, ${formatPercent(value, total)}%)`;
}

function PieWithLegend({ title, slices, testId, resolvedTheme }) {
  const total = slices.reduce((sum, slice) => sum + slice.value, 0);
  const visible = slices.filter((slice) => slice.value > 0);
  return (
    <div data-testid={testId} className="mb-4">
      <h3 className="mb-1 text-sm font-semibold">{title}</h3>
      {total === 0 ? (
        <p className="text-sm text-slate-500 dark:text-slate-400">No solved tasks.</p>
      ) : (
        <>
          <ResponsiveContainer width="100%" height={160}>
            <PieChart>
              <Pie data={visible} dataKey="value" nameKey="name" outerRadius={70}>
                {visible.map((slice) => (
                  <Cell key={slice.name} fill={slice.color} />
                ))}
              </Pie>
              <Tooltip {...tooltipStyle(resolvedTheme)} />
            </PieChart>
          </ResponsiveContainer>
          <ul className="flex flex-wrap gap-x-4 gap-y-1 text-sm">
            {slices.map((slice) => (
              <li key={slice.name} className="flex items-center gap-1">
                <span className="inline-block h-3 w-3 rounded-sm" style={{ backgroundColor: slice.color }} />
                {legendLabel(slice.name, slice.value, total)}
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );
}

function AiShareBarChart({ items, resolvedTheme }) {
  const [expanded, setExpanded] = useState(false);
  const data = items.map((item) => {
    const aiCount = item.aiCount ?? 0;
    const nonAiCount = item.nonAiCount ?? 0;
    const total = aiCount + nonAiCount;
    return {
      project: item.project,
      aiCount,
      nonAiCount,
      aiPercent: formatPercent(aiCount, total),
      nonAiPercent: total > 0 ? 100 - formatPercent(aiCount, total) : 0,
    };
  });
  const hasData = data.some((row) => row.aiCount + row.nonAiCount > 0);
  const tooltipFormatter = (value, name, entry) => {
    const row = entry.payload;
    const count = name === "% AI" ? row.aiCount : row.nonAiCount;
    return [`${value}% (${count})`, name];
  };
  return (
    <div data-testid="solved-ai-chart" className="mb-4">
      <div className="mb-1 flex items-center gap-1">
        <button
          type="button"
          onClick={() => setExpanded((value) => !value)}
          aria-expanded={expanded}
          aria-controls="solved-ai-details"
          aria-label={expanded ? "Collapse AI vs non-AI details" : "Expand AI vs non-AI details"}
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
            className={`transition-transform ${expanded ? "rotate-180" : ""}`}
          >
            <path d="M5 8l5 5 5-5" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
        </button>
        <h3 className="text-sm font-semibold">AI vs non-AI per project</h3>
      </div>
      {expanded && (
        <div id="solved-ai-details">
          {hasData && (
            <ul className="mb-2 text-sm">
              {data.map((row) => (
                <li key={row.project}>
                  {row.project}: AI ({row.aiCount}, {row.aiPercent}%); non-AI ({row.nonAiCount}, {row.nonAiPercent}%).
                </li>
              ))}
            </ul>
          )}
          {!hasData ? (
            <p className="text-sm text-slate-500 dark:text-slate-400">No solved tasks.</p>
          ) : (
            <ResponsiveContainer width="100%" height={260}>
              <BarChart data={data}>
                <XAxis dataKey="project" stroke={CHART_TEXT[resolvedTheme]} />
                <YAxis domain={[0, 100]} tickFormatter={(value) => `${value}%`} stroke={CHART_TEXT[resolvedTheme]} />
                <Tooltip formatter={tooltipFormatter} {...tooltipStyle(resolvedTheme)} />
                <Legend wrapperStyle={{ color: CHART_TEXT[resolvedTheme] }} />
                <Bar dataKey="aiPercent" name="% AI" stackId="share" fill={AI_COLORS.ai} />
                <Bar dataKey="nonAiPercent" name="% non-AI" stackId="share" fill={AI_COLORS.nonAi} />
              </BarChart>
            </ResponsiveContainer>
          )}
        </div>
      )}
    </div>
  );
}

function SolvedByProjectPanel({ labelsVersion, onLabelsSaved, resolvedTheme }) {
  const state = useApiData("/api/stats/solved-by-project");
  useReloadOn(labelsVersion, state.reload);
  const { canEdit } = useAuth();
  const [editingState, setEditing] = useState(false);
  const editing = editingState && canEdit;
  return (
    <Panel
      title="Tasks solved per project"
      state={state}
      emptyText="No solved tasks yet."
      extra={
        editing && (
          <AiLabelsEditor
            onCancel={() => setEditing(false)}
            onSaved={() => {
              setEditing(false);
              onLabelsSaved();
            }}
          />
        )
      }
      actions={
        canEdit &&
        !editing && (
          <button
            type="button"
            onClick={() => setEditing(true)}
            className="rounded border border-slate-300 dark:border-slate-600 px-2 py-1 text-sm"
          >
            Edit AI labels
          </button>
        )
      }
    >
      {(items) => (
        <div>
          <PieWithLegend
            resolvedTheme={resolvedTheme}
            testId="solved-total-chart"
            title="Solved tasks per project"
            slices={items.map((item, index) => ({
              name: item.project,
              value: item.solvedCount,
              color: PROJECT_COLORS[index % PROJECT_COLORS.length],
            }))}
          />
          <AiShareBarChart items={items} resolvedTheme={resolvedTheme} />
        </div>
      )}
    </Panel>
  );
}

const NEEDS_CLARIFICATION_LABEL = "aiagent-needs-clarification";

function isTaskEditable(task, failureLabel, clarificationLabel) {
  return (
    hasLabelIgnoreCase(task.labels, failureLabel) ||
    hasLabelIgnoreCase(task.labels, clarificationLabel || NEEDS_CLARIFICATION_LABEL)
  );
}

function hasLabelIgnoreCase(labels, label) {
  if (!label) return false;
  const target = String(label).toLowerCase();
  return (labels ?? []).some((l) => String(l).toLowerCase() === target);
}

export const DEFAULT_CARD_BADGE_LABELS = ["ai-approved", "aiagent-needs-clarification", "aiagent-ready-to-merge"];

function ActiveAiTasksPanel({ labelsVersion, tasksVersion, agentState }) {
  const { canEdit } = useAuth();
  const [openKey, setOpenKey] = useState(null);
  const [editingState, setEditing] = useState(false);
  // Without a login the panel is read-only: no status editor and no "add text" form on the cards.
  const editing = editingState && canEdit;
  const state = useApiData("/api/tasks/active-ai", { pollMs: POLL_INTERVAL_MS });
  // Labels shown as badges on the cards (Dashboard.CardLabels); empty or unavailable means the defaults.
  const [cardLabels, setCardLabels] = useState(DEFAULT_CARD_BADGE_LABELS);
  const loadCardLabels = () =>
    getCardLabels()
      .then((data) => setCardLabels(data.labels?.length ? data.labels : DEFAULT_CARD_BADGE_LABELS))
      .catch(() => {});
  useEffect(() => {
    loadCardLabels();
  }, []);
  // Label names that gate the Approve button (from workflow_labels); defaults until loaded.
  const [approvalLabels, setApprovalLabels] = useState({
    approvalLabel: "aiagent-awaiting-approval",
    approvedLabel: "aiagent-approved",
    mergeRequestedLabel: "aiagent-merge-requested",
    readyToMergeLabel: "aiagent-ready-to-merge",
    failureLabel: "aiagent-failed",
    needsCloserLookLabel: "aiagent-needs-closer-look",
    clarificationLabel: NEEDS_CLARIFICATION_LABEL,
  });
  const [flowSteps, setFlowSteps] = useState([]);
  const [jiraBaseUrl, setJiraBaseUrl] = useState(null);
  useEffect(() => {
    request("/api/tasks/config")
      .then((data) => {
        setFlowSteps(Array.isArray(data.steps) ? data.steps : []);
        setJiraBaseUrl(data.jiraBaseUrl ?? null);
        setApprovalLabels((prev) => ({
          approvalLabel: data.approvalLabel || prev.approvalLabel,
          approvedLabel: data.approvedLabel || prev.approvedLabel,
          mergeRequestedLabel: data.mergeRequestedLabel || prev.mergeRequestedLabel,
          readyToMergeLabel: data.readyToMergeLabel || prev.readyToMergeLabel,
          failureLabel: data.failureLabel || prev.failureLabel,
          needsCloserLookLabel: data.needsCloserLookLabel || prev.needsCloserLookLabel,
          clarificationLabel: data.clarificationLabel || prev.clarificationLabel,
        }));
      })
      .catch(() => {});
  }, []);
  const [moving, setMoving] = useState(null);
  const [moveError, setMoveError] = useState({});
  const move = async (key, step) => {
    setMoving(key);
    setMoveError((prev) => ({ ...prev, [key]: null }));
    try {
      await moveTask(key, step);
      state.reload();
    } catch (err) {
      setMoveError((prev) => ({ ...prev, [key]: err.message || "Move failed" }));
    } finally {
      setMoving(null);
    }
  };
  const [historyOpen, setHistoryOpen] = useState({});
  const [editOpenKey, setEditOpenKey] = useState(null);
  const [approving, setApproving] = useState(null);
  const [approveError, setApproveError] = useState({});
  const approve = async (key) => {
    setApproving(key);
    setApproveError((prev) => ({ ...prev, [key]: null }));
    try {
      await approveTask(key);
      state.reload();
    } catch (err) {
      setApproveError((prev) => ({ ...prev, [key]: err.message || "Approval failed" }));
    } finally {
      setApproving(null);
    }
  };
  const [merging, setMerging] = useState(null);
  const [mergeRequested, setMergeRequested] = useState({});
  const [mergeError, setMergeError] = useState({});
  const merge = async (key) => {
    setMerging(key);
    setMergeError((prev) => ({ ...prev, [key]: null }));
    try {
      await mergeTask(key);
      setMergeRequested((prev) => ({ ...prev, [key]: true }));
      state.reload();
    } catch (err) {
      setMergeError((prev) => ({ ...prev, [key]: err.message || "Merge request failed" }));
    } finally {
      setMerging(null);
    }
  };
  const [starting, setStarting] = useState(null);
  const [startError, setStartError] = useState({});
  const start = async (key) => {
    setStarting(key);
    setStartError((prev) => ({ ...prev, [key]: null }));
    try {
      await startTask(key);
      state.reload();
    } catch (err) {
      setStartError((prev) => ({ ...prev, [key]: err.message || "Start failed" }));
    } finally {
      setStarting(null);
    }
  };
  const [retrying, setRetrying] = useState(null);
  const [retryError, setRetryError] = useState({});
  const retry = async (key) => {
    setRetrying(key);
    setRetryError((prev) => ({ ...prev, [key]: null }));
    try {
      await retryTask(key);
      state.reload();
    } catch (err) {
      setRetryError((prev) => ({ ...prev, [key]: err.message || "Retry failed" }));
    } finally {
      setRetrying(null);
    }
  };
  const [wontFixing, setWontFixing] = useState(null);
  const [wontFixError, setWontFixError] = useState({});
  const wontFix = async (key) => {
    setWontFixing(key);
    setWontFixError((prev) => ({ ...prev, [key]: null }));
    try {
      await wontFixTask(key);
      state.reload();
    } catch (err) {
      setWontFixError((prev) => ({ ...prev, [key]: err.message || "Wont Fix failed" }));
    } finally {
      setWontFixing(null);
    }
  };
  const [closing, setClosing] = useState(null);
  const [closeError, setCloseError] = useState({});
  const close = async (key) => {
    setClosing(key);
    setCloseError((prev) => ({ ...prev, [key]: null }));
    try {
      await closeTask(key);
      state.reload();
    } catch (err) {
      setCloseError((prev) => ({ ...prev, [key]: err.message || "Close failed" }));
    } finally {
      setClosing(null);
    }
  };
  useEffect(() => {
    if (openKey && state.data && !state.data.some((task) => task.key === openKey)) {
      setOpenKey(null);
    }
  }, [state.data, openKey]);
  useEffect(() => {
    if (
      editOpenKey && state.data &&
      !state.data.some((task) => task.key === editOpenKey && isTaskEditable(task, approvalLabels.failureLabel, approvalLabels.clarificationLabel))
    ) {
      setEditOpenKey(null);
    }
  }, [state.data, editOpenKey, approvalLabels.failureLabel, approvalLabels.clarificationLabel]);
  useReloadOn(labelsVersion, state.reload);
  useReloadOn(tasksVersion, state.reload);
  const workingKeys = workingIssueKeys(agentState.agents, agentState.nowMs);
  return (
    <Panel
      title="Top 5 AI tasks"
      state={state}
      emptyText="No active AI tasks."
      extra={
        editing && (
          <>
            <ActiveStatusesEditor
              onCancel={() => setEditing(false)}
              onSaved={() => {
                setEditing(false);
                state.reload();
              }}
            />
            <CardLabelsEditor
              onCancel={() => setEditing(false)}
              onSaved={() => {
                setEditing(false);
                loadCardLabels();
              }}
            />
          </>
        )
      }
      actions={
        canEdit &&
        !editing && (
          <button
            type="button"
            aria-label="Configure statuses and labels"
            title="Configure statuses and labels"
            onClick={() => setEditing(true)}
            className="rounded border border-slate-300 dark:border-slate-600 px-2 py-1 text-sm"
          >
            <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
              <circle cx="12" cy="12" r="3" />
              <path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33h0a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51h0a1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82v0a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z" />
            </svg>
          </button>
        )
      }
    >
      {(items) => (
        <ul className="space-y-3">
          {items.map((task) => {
            const working = workingKeys.has(String(task.key).toLowerCase());
            const canEditTask = canEdit && isTaskEditable(task, approvalLabels.failureLabel, approvalLabels.clarificationLabel);
            return (
            <li
              key={task.key}
              data-testid="ai-task-card"
              data-working={working ? "true" : "false"}
              className={
                "rounded border-2 p-3 " +
                (working ? "border-blue-600 ring-2 ring-blue-300" : "border-slate-200 dark:border-slate-700")
              }
            >
              <div className="flex items-start justify-between gap-2">
              <button
                type="button"
                aria-expanded={canEdit ? openKey === task.key : undefined}
                disabled={!canEdit}
                title={canEdit ? undefined : "Log in to add text to this task"}
                onClick={() => setOpenKey(openKey === task.key ? null : task.key)}
                className="block min-w-0 flex-1 text-left disabled:cursor-default"
              >
              <div className="flex items-center justify-between gap-2">
                <span className="min-w-0 break-words font-semibold">
                  {task.key}
                  {working && <span className="sr-only"> (being worked on)</span>}
                </span>
                <span className="flex flex-wrap items-center justify-end gap-1">
                  {cardLabels.filter((l) => (task.labels ?? []).includes(l)).map((l) => (
                    <span
                      key={l}
                      data-testid="ai-task-label-badge"
                      className="rounded bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200 px-2 py-0.5 text-xs"
                    >
                      {l}
                    </span>
                  ))}
                  <span
                    data-testid="ai-task-status-badge"
                    title={task.reviewTotal > 0 ? `${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
                    aria-label={task.reviewTotal > 0 ? `${task.status}, ${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
                    className="rounded bg-slate-100 dark:bg-slate-700 px-2 py-0.5 text-xs"
                  >
                    {task.status}{task.reviewTotal > 0 ? ` ${task.reviewResolved}/${task.reviewTotal}` : ''}
                  </span>
                </span>
              </div>
              <p className="mt-1 break-words text-sm">{task.summary}</p>
              {task.description && (
                <p className="mt-1 line-clamp-3 whitespace-pre-line text-xs text-slate-500 dark:text-slate-400">
                  {task.description}
                </p>
              )}
              </button>
              {(() => {
                const failing = agentsWithErrorForIssue(agentState.agents, task.key, agentState.nowMs);
                return failing.length > 0 ? (
                  <ErrorIcon
                    className="shrink-0 pt-1"
                    label={`${task.key} error`}
                    lines={failing.flatMap((a) => errorLines(agentLastError(a, agentState.nowMs), a.name))}
                  />
                ) : null;
              })()}
              {canEditTask && (
                <button
                  type="button"
                  data-testid="ai-task-edit-button"
                  aria-label={`Edit ${task.key}`}
                  aria-expanded={editOpenKey === task.key}
                  onClick={() => setEditOpenKey(editOpenKey === task.key ? null : task.key)}
                  className="shrink-0 rounded border px-2 py-0.5 text-sm"
                >
                  Edit
                </button>
              )}
              </div>
              <div className="mt-2 flex items-center gap-2">
                <button
                  type="button"
                  data-testid="ai-task-history-button"
                  aria-expanded={!!historyOpen[task.key]}
                  aria-label={`Comments for ${task.key}`}
                  onClick={() => setHistoryOpen((prev) => ({ ...prev, [task.key]: !prev[task.key] }))}
                  className="rounded bg-slate-200 px-3 py-1 text-sm hover:bg-slate-300 dark:bg-slate-700 dark:hover:bg-slate-600"
                >
                  Comments
                </button>
              </div>
              {canEditTask && editOpenKey === task.key && (
                <TaskEditPanel
                  task={task}
                  onClose={() => setEditOpenKey(null)}
                  onSaved={() => {
                    setEditOpenKey(null);
                    state.reload();
                  }}
                />
              )}
              {task.jiraKey && jiraBaseUrl && (
                <div className="mt-1" data-testid="ai-task-jira">
                  <JiraLink baseUrl={jiraBaseUrl} jiraKey={task.jiraKey} />
                </div>
              )}
              {historyOpen[task.key] && <TaskHistory taskKey={task.key} />}
              {canEdit &&
                (task.labels ?? []).includes(approvalLabels.approvalLabel) &&
                !(task.labels ?? []).includes(approvalLabels.approvedLabel) && (
                  <div className="mt-2">
                    <button
                      type="button"
                      data-testid="ai-task-approve-button"
                      aria-label={`Approve ${task.key}`}
                      disabled={approving === task.key}
                      onClick={() => approve(task.key)}
                      className="rounded bg-green-600 px-3 py-1 text-sm text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700 dark:hover:bg-green-600"
                    >
                      {approving === task.key ? "Approving..." : "Approve"}
                    </button>
                    {approveError[task.key] && (
                      <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                        {approveError[task.key]}
                      </p>
                    )}
                  </div>
                )}
              {canEdit &&
                (task.labels ?? []).includes(approvalLabels.readyToMergeLabel) &&
                !hasLabelIgnoreCase(task.labels, approvalLabels.failureLabel) &&
                (((task.labels ?? []).includes(approvalLabels.mergeRequestedLabel) || mergeRequested[task.key]) ? (
                  <p data-testid="ai-task-merge-requested" className="mt-2 text-sm text-slate-600 dark:text-slate-300">
                    Merge requested
                  </p>
                ) : (
                  <div className="mt-2">
                    <button
                      type="button"
                      data-testid="ai-task-merge-button"
                      aria-label={`Merge ${task.key}`}
                      disabled={merging === task.key}
                      onClick={() => merge(task.key)}
                      className="rounded bg-purple-600 px-3 py-1 text-sm text-white hover:bg-purple-700 disabled:opacity-50 dark:bg-purple-700 dark:hover:bg-purple-600"
                    >
                      {merging === task.key ? "Requesting merge..." : "Merge"}
                    </button>
                    {(task.labels ?? []).includes(approvalLabels.needsCloserLookLabel) && (
                      <span
                        data-testid="ai-task-closer-look-warning"
                        role="img"
                        title="PR stated: Needs a closer look"
                        aria-label="PR stated: Needs a closer look"
                        className="ml-2 cursor-help text-amber-500 dark:text-amber-400"
                      >
                        ⚠
                      </span>
                    )}
                    {mergeError[task.key] && (
                      <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                        {mergeError[task.key]}
                      </p>
                    )}
                  </div>
                ))}
              {canEdit && flowSteps.length > 0 && (
                <div className="mt-2 flex items-center gap-2">
                  <label className="text-xs text-slate-500 dark:text-slate-400" htmlFor={`move-${task.key}`}>
                    Move to
                  </label>
                  <select
                    id={`move-${task.key}`}
                    data-testid="ai-task-move-select"
                    aria-label={`Move ${task.key} to step`}
                    disabled={moving === task.key}
                    value={task.statusKey}
                    onChange={(e) => move(task.key, e.target.value)}
                    className="rounded border border-slate-300 bg-white px-1 py-0.5 text-xs dark:border-slate-600 dark:bg-slate-900"
                  >
                    {flowSteps.map((step) => (
                      <option key={step.key} value={step.key}>
                        {step.name}
                      </option>
                    ))}
                  </select>
                  {moveError[task.key] && (
                    <p role="alert" className="text-xs text-red-600 dark:text-red-400">
                      {moveError[task.key]}
                    </p>
                  )}
                </div>
              )}
              {canEdit && task.statusKey === "Backlog" && (
                <div className="mt-2">
                  <button
                    type="button"
                    data-testid="ai-task-start-button"
                    aria-label={`Start ${task.key}`}
                    disabled={starting === task.key}
                    onClick={() => start(task.key)}
                    className="rounded bg-blue-600 px-3 py-1 text-sm text-white hover:bg-blue-700 disabled:opacity-50 dark:bg-blue-700 dark:hover:bg-blue-600"
                  >
                    {starting === task.key ? "Starting..." : "Start"}
                  </button>
                  {startError[task.key] && (
                    <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                      {startError[task.key]}
                    </p>
                  )}
                </div>
              )}
              {canEdit && (
                <div className="mt-2">
                  {hasLabelIgnoreCase(task.labels, approvalLabels.failureLabel) && (
                    <button
                      type="button"
                      data-testid="ai-task-retry-button"
                      aria-label={`Retry ${task.key}`}
                      disabled={retrying === task.key || wontFixing === task.key || closing === task.key}
                      onClick={() => retry(task.key)}
                      className="mr-2 rounded bg-red-600 px-3 py-1 text-sm text-white hover:bg-red-700 disabled:opacity-50 dark:bg-red-700 dark:hover:bg-red-600"
                    >
                      {retrying === task.key ? "Retrying..." : "Retry"}
                    </button>
                  )}
                  {!working && (
                    <button
                      type="button"
                      data-testid="ai-task-wontfix-button"
                      aria-label={`Won't fix ${task.key}`}
                      disabled={retrying === task.key || wontFixing === task.key || closing === task.key}
                      onClick={() => wontFix(task.key)}
                      className="rounded bg-green-600 px-3 py-1 text-sm text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700 dark:hover:bg-green-600"
                    >
                      {wontFixing === task.key ? "Closing..." : "Wont Fix"}
                    </button>
                  )}
                  {hasLabelIgnoreCase(task.labels, approvalLabels.failureLabel) && (
                    <>
                  <button
                    type="button"
                    data-testid="ai-task-close-button"
                    aria-label={`Close ${task.key}`}
                    disabled={retrying === task.key || wontFixing === task.key || closing === task.key}
                    onClick={() => close(task.key)}
                    className="ml-2 rounded bg-gray-600 px-3 py-1 text-sm text-white hover:bg-gray-700 disabled:opacity-50 dark:bg-gray-700 dark:hover:bg-gray-600"
                  >
                    {closing === task.key ? "Closing..." : "Close"}
                  </button>
                  {closeError[task.key] && (
                    <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                      {closeError[task.key]}
                    </p>
                  )}
                  {retryError[task.key] && (
                    <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                      {retryError[task.key]}
                    </p>
                  )}
                    </>
                  )}
                  {wontFixError[task.key] && (
                    <p role="alert" className="mt-1 text-xs text-red-600 dark:text-red-400">
                      {wontFixError[task.key]}
                    </p>
                  )}
                </div>
              )}
              {canEdit && openKey === task.key && <AddTextPanel task={task} onClose={() => setOpenKey(null)} />}
            </li>
            );
          })}
        </ul>
      )}
    </Panel>
  );
}

function Dashboard({ theme, resolvedTheme, setTheme }) {
  const [tasksVersion, setTasksVersion] = useState(0);
  const { title } = useTeamName();
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [agentState, setAgentState] = useState(() => ({
    agents: null,
    nowMs: Date.now(),
    fetchedAt: Date.now(),
    error: null,
  }));
  const agentReloadRef = useRef(() => {});
  const reloadAgents = useCallback(() => agentReloadRef.current(), []);
  const [labelsVersion, setLabelsVersion] = useState(0);
  const handleLabelsSaved = () => setLabelsVersion((v) => v + 1);
  const headerRef = useRef(null);
  const mainRef = useRef(null);
  const navRef = useRef(null);
  const [activePage, setActivePage] = useState(null);
  useEffect(() => {
    let cancelled = false;
    let inFlight = false;
    let reloadPending = false;
    const advanceClock = () => {
      setAgentState((prev) => {
        const localNow = Date.now();
        return { ...prev, nowMs: prev.nowMs + Math.max(0, localNow - prev.fetchedAt), fetchedAt: localNow };
      });
    };
    const load = () => {
      if (inFlight) {
        reloadPending = true;
        return;
      }
      inFlight = true;
      listAgents()
        .then(({ agents, nowMs }) => {
          if (!cancelled) setAgentState({ agents, nowMs, fetchedAt: Date.now(), error: null });
        })
        .catch((error) => {
          if (!cancelled) {
            setAgentState((prev) => {
              const localNow = Date.now();
              return {
                ...prev,
                nowMs: prev.nowMs + Math.max(0, localNow - prev.fetchedAt),
                fetchedAt: localNow,
                error: error.message,
              };
            });
          }
        })
        .finally(() => {
          inFlight = false;
          if (!cancelled && reloadPending) {
            reloadPending = false;
            load();
          }
        });
    };
    agentReloadRef.current = load;
    load();
    const timer = setInterval(() => {
      advanceClock();
      load();
    }, POLL_INTERVAL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
      agentReloadRef.current = () => {};
    };
  }, []);
  return (
    <>
    <div className="min-h-screen bg-slate-50 dark:bg-slate-950 text-slate-900 dark:text-slate-100 flex">
      <SideMenu activePage={activePage} onSelect={setActivePage} navRef={navRef} />
      <div className="min-w-0 flex-1">
      <header ref={headerRef} className="bg-slate-900 px-6 py-4 shadow lg:grid lg:grid-cols-[1fr_auto_1fr] lg:items-center lg:gap-4">
        <div className="mb-2 flex justify-center lg:mb-0 lg:justify-start">
        </div>
        <h1 className="text-2xl font-bold text-white text-center">
          <button type="button" onClick={() => setActivePage(null)} className="focus:outline-none focus:ring-2 focus:ring-sky-400">
            {title}
          </button>
        </h1>
        <div className="mt-2 flex flex-wrap items-center justify-center gap-3 lg:mt-0 lg:justify-end">
          <ThemeToggle theme={theme} onChange={setTheme} />
          <button
            type="button"
            aria-label="Settings"
            aria-haspopup="dialog"
            data-testid="settings-button"
            onClick={() => setSettingsOpen(true)}
            className="rounded p-2 text-white hover:bg-slate-700 focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            <svg viewBox="0 0 24 24" className="h-6 w-6" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
              <path strokeLinecap="round" strokeLinejoin="round" d="M10.325 4.317c.426-1.756 2.924-1.756 3.35 0a1.724 1.724 0 002.573 1.066c1.543-.94 3.31.826 2.37 2.37a1.724 1.724 0 001.065 2.572c1.756.426 1.756 2.924 0 3.35a1.724 1.724 0 00-1.066 2.573c.94 1.543-.826 3.31-2.37 2.37a1.724 1.724 0 00-2.572 1.065c-.426 1.756-2.924 1.756-3.35 0a1.724 1.724 0 00-2.573-1.066c-1.543.94-3.31-.826-2.37-2.37a1.724 1.724 0 00-1.065-2.572c-1.756-.426-1.756-2.924 0-3.35a1.724 1.724 0 001.066-2.573c-.94-1.543.826-3.31 2.37-2.37.996.608 2.296.07 2.572-1.065z" />
              <path strokeLinecap="round" strokeLinejoin="round" d="M15 12a3 3 0 11-6 0 3 3 0 016 0z" />
            </svg>
          </button>
        </div>
      </header>
      {settingsOpen && <SettingsOverlay onClose={() => setSettingsOpen(false)} />}
      {activePage ? (
        <main ref={mainRef} data-testid={`page-${activePage}`} className="p-6">
          {activePage === "analytics" && (
            <SolvedByProjectPanel labelsVersion={labelsVersion} onLabelsSaved={handleLabelsSaved} resolvedTheme={resolvedTheme} />
          )}
          {activePage === "rules" && <RulesEditor />}
          {activePage === "flow" && <FlowEditor />}
        </main>
      ) : (
      <main ref={mainRef} className="grid grid-cols-1 gap-6 p-6 xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]">
        <AgentSlots
          agents={agentState.agents}
          nowMs={agentState.nowMs}
          error={agentState.error}
          reloadAgents={reloadAgents}
        />
        <div className="space-y-6">
          <ModelOrbs agents={agentState.agents} nowMs={agentState.nowMs} />
          <NewTaskForm onCreated={() => setTasksVersion((v) => v + 1)} />
          <CompletedTasks />
        </div>
        <div className="space-y-6">
          <ActiveAiTasksPanel labelsVersion={labelsVersion} tasksVersion={tasksVersion} agentState={agentState} />
          <JiraIssuesPanel tasksVersion={tasksVersion} onChanged={() => setTasksVersion((v) => v + 1)} />
        </div>
      </main>
      )}
      </div>
    </div>
    </>
  );
}

// The dashboard is public and read-only until the user logs in; the login page replaces it only
// while open (header "Log in" button, or a write that failed with 401).
function AuthGate() {
  const { status, loginOpen } = useAuth();
  const { theme, resolvedTheme, setTheme } = useTheme();
  if (status === "loading") {
    return (
      <div className="flex min-h-screen items-center justify-center bg-slate-50 dark:bg-slate-950 text-slate-500 dark:text-slate-400">
        <p role="status">Loading...</p>
      </div>
    );
  }
  if (loginOpen) {
    return <LoginPage theme={theme} onThemeChange={setTheme} />;
  }
  return <Dashboard theme={theme} resolvedTheme={resolvedTheme} setTheme={setTheme} />;
}

export default function App() {
  return (
    <AuthProvider>
      <TeamNameProvider>
        <AuthGate />
      </TeamNameProvider>
    </AuthProvider>
  );
}
