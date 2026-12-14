import { Bar, BarChart, Cell, Legend, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import useApiData from "./useApiData.js";
import useCardAction from "./useCardAction.js";
import { NewTaskBar, request } from "./TaskEditor.jsx";
import TaskDetail, { MergeButton, NeedsCloserLookBadge, hasFlag } from "./TaskDetail.jsx";
import AgentSlots from "./AgentSlots.jsx";
import AgentsPage from "./AgentsPage.jsx";
import ProjectSelector from "./ProjectSelector.jsx";
import ModelOrbs from "./ModelOrbs.jsx";
import CompletedTasks from "./CompletedTasks.jsx";
import { bumpVersion } from "./versionBump.js";
import ActiveStatusesEditor from "./ActiveStatusesEditor.jsx";
import StatusOrderEditor from "./StatusOrderEditor.jsx";
import { collectKnownStatuses } from "./statusOrder.js";
import CardLabelsEditor from "./CardLabelsEditor.jsx";
import AiLabelsEditor from "./AiLabelsEditor.jsx";
import { AuthProvider, useAuth } from "./auth.jsx";
import LoginPage from "./LoginPage.jsx";
import { pageRequiresLogin } from "./navPages.js";
import ErrorIcon from "./ErrorIcon.jsx";
import ErrorBoundary from "./ErrorBoundary.jsx";
import { POLL_INTERVAL_MS, agentLastError, agentsWithErrorForIssue, errorLines, getCardLabels, getStatusOrder, getWaitingAlertMinutes, listAgents, listFlowSteps, mergeTask, workingCapabilitiesByKey, workingIssueKeys } from "./agentApi.js";
import { sparringState } from "./sparringState.js";
import { needsCloserLookBadge } from "./needsCloserLookBadge.js";
import { waitingForInput as waitingForInputRule } from "./waitingForInput.js";
import { waitingDuration, DEFAULT_WAITING_ALERT_MINUTES } from "./waitingDuration.js";
import { ancestorsOfWorking, descendantCapabilities, groupByParent } from "./groupByParent.js";
import { isSubtasksOpen, subtaskPercent } from "./subtaskExpand.js";
import { subtaskStatusClass, subtaskStatusLabel, subtaskBadgeClass, smallViewPctBadgeClass } from "./subtaskStatusColor.js";
import useTheme from "./useTheme.js";
import useCardDetailLevel from "./useCardDetailLevel.js";
import useTaskSortMode from "./useTaskSortMode.js";
import { sortTasks } from "./taskSort.js";
import { filterTasks, isAllOn, loadTaskFilter, saveTaskFilter, toggleFilter } from "./taskFilter.js";
import { CARD_DETAIL_LEVELS, detailLevelLayout, truncateTitle } from "./cardDetailLevel.js";
import ThemeToggle from "./ThemeToggle.jsx";
import ProjectsEditor from "./ProjectsEditor.jsx";
import SettingsOverlay from "./SettingsOverlay.jsx";
import RulesEditor from "./RulesEditor.jsx";
import LlmModelsEditor from "./LlmModelsEditor.jsx";
import FlowEditor from "./FlowEditor.jsx";
import JiraIssuesPanel, { JiraLink, jiraProjectOf } from "./JiraIssues.jsx";
import UsagePanel from "./UsagePanel.jsx";
import SideMenu from "./SideMenu.jsx";
import CollapsibleSection from "./CollapsibleSection.jsx";
import { TeamNameProvider, useTeamName } from "./useTeamName.jsx";
import { filterAgentsByProjects } from "./projectSelectionStore.js";
import { ProjectSelectionProvider, useProjectSelection } from "./useProjectSelection.jsx";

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

function Panel({ title, state, emptyText, children, actions, extra, before, bare = false }) {
  const { data, loading, error } = state;
  return (
    <section className={bare ? undefined : "rounded-lg bg-white dark:bg-slate-800 p-4 shadow"}>
      {!bare && (
        <div className="mb-3 flex items-center justify-between gap-2">
          <h2 className="text-lg font-semibold">{title}</h2>
          {actions}
        </div>
      )}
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

function SolvedByProjectPanel({ labelsVersion, resolvedTheme }) {
  const state = useApiData("/api/stats/solved-by-project");
  useReloadOn(labelsVersion, state.reload);
  const { isSelected } = useProjectSelection();
  return (
    <Panel
      title="Tasks solved per project"
      state={state}
      emptyText="No solved tasks yet."
    >
      {(allItems) => {
        const items = allItems.filter((item) => isSelected(item.project));
        return (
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
        );
      }}
    </Panel>
  );
}

const NEEDS_CLARIFICATION_LABEL = "aiagent-needs-clarification";

function hasLabelIgnoreCase(labels, label) {
  if (!label) return false;
  const target = String(label).toLowerCase();
  return (labels ?? []).some((l) => String(l).toLowerCase() === target);
}

export const DEFAULT_CARD_BADGE_LABELS = ["ai-approved", "aiagent-needs-clarification", "aiagent-ready-to-merge"];

// DFAI-447: person icon; the tooltip shows the wait and the colour turns red once it is over the threshold.
function WaitingIcon({ waitingSince, nowMs, thresholdMinutes, testId = "ai-task-human-input-icon" }) {
  const wait = waitingDuration(waitingSince, nowMs, thresholdMinutes);
  const label = wait ? `Waiting for your input for ${wait.text}` : "Requires your input";
  const color = wait?.overThreshold ? "text-red-600" : "text-amber-500 dark:text-amber-400";
  return (
    <span data-testid={testId} role="img" title={label} aria-label={label} className={`inline-flex shrink-0 items-center ${color}`}>
      <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className="h-4 w-4">
        <path d="M10 2a4 4 0 100 8 4 4 0 000-8zM3 17a7 7 0 0114 0v1H3v-1z" />
      </svg>
    </span>
  );
}

function ActiveAiTasksPanel({ labelsVersion, tasksVersion, agentState }) {
  const { canEdit } = useAuth();
  const { projects, isSelected } = useProjectSelection();
  // The task shown in the task dialog (edit + conversation); it stays open even if the task leaves the list.
  const [detailKey, setDetailKey] = useState(null);
  // Re-render about once a minute so waiting tooltips and colours stay current; the threshold comes from settings.
  const [nowMs, setNowMs] = useState(() => Date.now());
  useEffect(() => {
    const id = setInterval(() => setNowMs(Date.now()), 60000);
    return () => clearInterval(id);
  }, []);
  const [waitingAlertMinutes, setWaitingAlertMinutes] = useState(DEFAULT_WAITING_ALERT_MINUTES);
  useEffect(() => {
    let cancelled = false;
    getWaitingAlertMinutes()
      .then((body) => {
        if (!cancelled && Number.isInteger(body?.waitingAlertMinutes)) setWaitingAlertMinutes(body.waitingAlertMinutes);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [nowMs]);
  // Hidden projects are excluded server-side so the five-task limit applies after the project filter.
  const excluded = projects.filter((key) => !isSelected(key));
  const activeAiUrl = excluded.length
    ? `/api/tasks/active-ai?exclude=${encodeURIComponent(excluded.join(","))}`
    : "/api/tasks/active-ai";
  const state = useApiData(activeAiUrl, { pollMs: POLL_INTERVAL_MS });
  // Labels shown as badges on the cards (Dashboard.CardLabels); empty or unavailable means the defaults.
  const [cardLabels, setCardLabels] = useState(DEFAULT_CARD_BADGE_LABELS);
  const loadCardLabels = () =>
    getCardLabels()
      .then((data) => setCardLabels(data.labels?.length ? data.labels : DEFAULT_CARD_BADGE_LABELS))
      .catch(() => {});
  // Reload when labels are saved on the config page (labelsVersion bumped in App level state).
  useEffect(() => {
    loadCardLabels();
  }, [labelsVersion]);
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
  // Configured status order for status sort; empty (or a failed fetch) means the hardcoded order.
  const [statusOrder, setStatusOrder] = useState([]);
  useEffect(() => {
    let cancelled = false;
    getStatusOrder()
      .then((data) => !cancelled && setStatusOrder(Array.isArray(data?.statuses) ? data.statuses : []))
      .catch(() => !cancelled && setStatusOrder([]));
    return () => {
      cancelled = true;
    };
  }, [labelsVersion, tasksVersion]);
  const { level: detailLevel, setLevel: setDetailLevel } = useCardDetailLevel();
  const { mode: sortMode, setMode: setSortMode } = useTaskSortMode();
  const [taskFilter, setTaskFilter] = useState(loadTaskFilter);
  useEffect(() => {
    saveTaskFilter(taskFilter);
  }, [taskFilter]);
  const layout = detailLevelLayout(detailLevel);
  const [jiraBaseUrl, setJiraBaseUrl] = useState(null);
  useEffect(() => {
    request("/api/tasks/config")
      .then((data) => {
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
  useReloadOn(labelsVersion, state.reload);
  useReloadOn(tasksVersion, state.reload);
  const workingKeys = workingIssueKeys(agentState.agents, agentState.nowMs);
  // Small view: capabilities of the agents working on each task (recomputed on every agent poll).
  const workingCaps = workingCapabilitiesByKey(agentState.agents, agentState.nowMs);
  // Merge button on cards: busy task key, keys with a merge just requested, and the last error.
  // DFAI-354: per-parent user overrides (lowercase key -> open) for the subtask list. Without an override the list is
  // open when the completed percentage is above 0. Not persisted.
  const [subtaskOverrides, setSubtaskOverrides] = useState(() => new Map());
  const toggleSubtasks = (task) =>
    setSubtaskOverrides((prev) => {
      const next = new Map(prev);
      next.set(String(task.key).toLowerCase(), !isSubtasksOpen(task, prev));
      return next;
    });
  const [mergeRequestedKeys, setMergeRequestedKeys] = useState([]);
  // Reconcile the optimistic state with each refresh: once the server labels no longer carry the
  // merge-requested label (e.g. the request failed), drop the local override so the user can retry.
  useEffect(() => {
    if (!Array.isArray(state.data)) return;
    setMergeRequestedKeys((prev) => {
      const next = prev.filter((key) => {
        const task = state.data.find((t) => t.key === key);
        return task && hasFlag(task.labels, approvalLabels.mergeRequestedLabel);
      });
      return next.length === prev.length ? prev : next;
    });
  }, [state.data, approvalLabels.mergeRequestedLabel]);
  const { busyKey: mergeBusy, error: mergeError, run: requestMerge } = useCardAction(mergeTask, {
    fallbackMessage: "merge failed",
    onSuccess: (key) => {
      setMergeRequestedKeys((prev) => [...prev, key]);
      state.reload();
    },
  });
  const { busyKey: approveBusy, error: approveError, run: requestApprove } = useCardAction(
    (key) => request(`/api/tasks/${encodeURIComponent(key)}/approve-plan`, { method: "POST" }),
    {
      fallbackMessage: "approve failed",
      onSuccess: () => state.reload(),
    },
  );
  return (
    <>
    <Panel
      bare
      state={state}
      emptyText="No active AI tasks."
    >
      {(allItems) => {
        const items = allItems.filter((task) => isSelected(task.projectKey ?? jiraProjectOf(task.key)));
        const visibleItems = filterTasks(items, taskFilter);
        const filterButtons = [
          ["all", "All", isAllOn(taskFilter)],
          ["sparring", "Sparring", taskFilter.sparring],
          ["tasks", "Tasks", taskFilter.tasks],
        ];
        const itemKeys = new Set(items.map((t) => String(t.key).toLowerCase()));
        const childWorkingKeys = ancestorsOfWorking(allItems, workingKeys);
        return items.length === 0 ? (
          <p className="text-slate-500 dark:text-slate-400">No active AI tasks in the selected projects.</p>
        ) : (
        <>
        <div className="mb-2 flex items-center justify-end gap-2 text-xs">
          <div role="group" aria-label="Task filter" className="flex gap-1">
            {filterButtons.map(([which, label, on]) => (
              <button
                key={which}
                type="button"
                data-testid={`ai-task-filter-${which}`}
                aria-pressed={on}
                onClick={() => setTaskFilter(toggleFilter(taskFilter, which))}
                className={`rounded border px-2 py-1 ${
                  on
                    ? "border-sky-600 bg-sky-600 text-white dark:border-sky-500 dark:bg-sky-500"
                    : "border-slate-300 bg-white dark:border-slate-600 dark:bg-slate-800"
                }`}
              >
                {label}
              </button>
            ))}
          </div>
          <label htmlFor="ai-task-sort" className="text-slate-500 dark:text-slate-400">Sort by</label>
          <select
            id="ai-task-sort"
            data-testid="ai-task-sort"
            value={sortMode}
            onChange={(e) => setSortMode(e.target.value)}
            className="rounded border border-slate-300 bg-white px-2 py-1 dark:border-slate-600 dark:bg-slate-800"
          >
            <option value="id">AI task ID</option>
            <option value="status">Status</option>
          </select>
          <label htmlFor="ai-card-detail-level" className="text-slate-500 dark:text-slate-400">Detail level</label>
          <select
            id="ai-card-detail-level"
            data-testid="ai-card-detail-level"
            value={detailLevel}
            onChange={(e) => setDetailLevel(e.target.value)}
            className="rounded border border-slate-300 bg-white px-2 py-1 dark:border-slate-600 dark:bg-slate-800"
          >
            {CARD_DETAIL_LEVELS.map((l) => (
              <option key={l} value={l}>{l.charAt(0).toUpperCase() + l.slice(1)}</option>
            ))}
          </select>
        </div>
        {!taskFilter.sparring && !taskFilter.tasks && (
          <p data-testid="ai-task-filter-empty" className="text-slate-500 dark:text-slate-400">No filter selected</p>
        )}
        {(taskFilter.sparring || taskFilter.tasks) && visibleItems.length === 0 && (
          <p data-testid="ai-task-no-matching" className="text-slate-500 dark:text-slate-400">No matching tasks</p>
        )}
        <ul className="space-y-3">
          {groupByParent(sortTasks(visibleItems, sortMode, approvalLabels.mergeRequestedLabel, statusOrder), () => false).map(({ task, depth }) => {
            const subtask = depth > 0;
            const working = workingKeys.has(String(task.key).toLowerCase());
            const childWorking = childWorkingKeys.has(String(task.key).toLowerCase());
            const highlighted = working || childWorking;
            const sparring = sparringState(task.flags);
            const waitingForInput = waitingForInputRule(task.labels, approvalLabels, sparring?.awaitingUser);
            // Backlog tasks are not started yet: a dotted border sets them apart (darker, so the dots stay visible).
            const backlog = task.statusKey === "Backlog";
            const keyButton = (
              <button
                type="button"
                data-testid="ai-task-key"
                aria-haspopup="dialog"
                title="Open the task and its conversation"
                onClick={() => setDetailKey(task.key)}
                className="min-w-0 break-words text-left font-semibold hover:underline"
              >
                {task.key}
                {working && <span className="sr-only"> (being worked on)</span>}
              </button>
            );
            const jiraLink = task.jiraKey && jiraBaseUrl ? (
              <span data-testid="ai-task-jira">
                <JiraLink baseUrl={jiraBaseUrl} jiraKey={task.jiraKey} />
              </span>
            ) : null;
            const editButton = (
              <button
                type="button"
                data-testid="ai-task-chat-button"
                aria-haspopup="dialog"
                aria-label={canEdit ? `Open ${task.key}: edit and conversation` : `Open ${task.key} and conversation`}
                title={canEdit ? "Edit the task" : "Open the task"}
                onClick={() => setDetailKey(task.key)}
                className="shrink-0 rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
              >
                <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className="h-4 w-4">
                  <path d="M13.586 3.586a2 2 0 112.828 2.828l-.793.793-2.828-2.828.793-.793zM11.379 5.793L3 14.172V17h2.828l8.38-8.379-2.83-2.828z" />
                </svg>
              </button>
            );
            const buttons = (
              <>
                {canEdit &&
                  hasFlag(task.labels, approvalLabels.readyToMergeLabel) &&
                  !hasFlag(task.labels, approvalLabels.failureLabel) && (
                    <MergeButton
                      needsCloserLook={hasFlag(task.labels, approvalLabels.needsCloserLookLabel)}
                      requested={hasFlag(task.labels, approvalLabels.mergeRequestedLabel) || mergeRequestedKeys.includes(task.key)}
                      busy={mergeBusy === task.key}
                      disabled={mergeBusy !== null}
                      onMerge={() => requestMerge(task.key)}
                      autoMergeBlocked={task.autoMergeBlocked}
                    />
                  )}
                {sparring?.canApprove && canEdit && (
                  <button
                    type="button"
                    data-testid="ai-task-approve-plan-button"
                    disabled={approveBusy !== null}
                    onClick={() => requestApprove(task.key)}
                    className="rounded bg-green-600 px-2 py-0.5 text-xs font-medium text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700"
                  >
                    {approveBusy === task.key ? "Approving..." : "Approve Plan"}
                  </button>
                )}
                {layout.level !== "small" && editButton}
                {mergeError?.key === task.key && (
                  <span data-testid="ai-task-merge-error" role="alert" className="text-xs text-red-600 dark:text-red-400">
                    {mergeError.message}
                  </span>
                )}
                {approveError?.key === task.key && (
                  <span data-testid="ai-task-approve-error" role="alert" className="text-xs text-red-600 dark:text-red-400">
                    {approveError.message}
                  </span>
                )}
              </>
            );
            const extraBadges = (
              <>
                {cardLabels
                  .filter((l) => (task.labels ?? []).includes(l) && !hasFlag([l], approvalLabels.readyToMergeLabel) && !hasFlag([l], approvalLabels.approvalLabel))
                  .map((l) => (
                  <span
                    key={l}
                    data-testid="ai-task-label-badge"
                    className={`rounded bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200 px-2 py-0.5 text-xs`}
                  >
                    {l}
                  </span>
                ))}
                {hasFlag(task.labels, approvalLabels.approvalLabel) && (
                  <span
                    data-testid="ai-task-awaiting-approval-badge"
                    title="Awaiting approval"
                    className={`rounded bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200 px-2 py-0.5 text-xs`}
                  >
                    Awaiting approval
                  </span>
                )}
                {!mergeRequestedKeys.includes(task.key) && needsCloserLookBadge(task, approvalLabels) &&<NeedsCloserLookBadge />}
              </>
            );
            const statusBadge = (
              <span
                data-testid="ai-task-status-badge"
                title={task.reviewTotal > 0 ? `${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
                aria-label={task.reviewTotal > 0 ? `${task.status}, ${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
                className="rounded bg-slate-100 dark:bg-slate-700 px-2 py-0.5 text-xs"
              >
                {task.status}{task.reviewTotal > 0 ? ` ${task.reviewResolved}/${task.reviewTotal}` : ''}
              </span>
            );
            // Small view only: percentage of completed subtasks, shown when the task has subtasks.
            const pctLabel = layout.level === "small" && task.subtaskTotal > 0 ? (
              <span
                data-testid="ai-task-pct"
                title={`${task.subtaskDone} of ${task.subtaskTotal} subtasks done`}
                aria-label={`Progress ${subtaskPercent(task)}%; ${task.subtaskDone} of ${task.subtaskTotal} subtasks done`}
                className={`rounded ${smallViewPctBadgeClass(subtaskPercent(task))} px-1.5 py-0.5 text-xs`}
              >
                {subtaskPercent(task)}%
              </span>
            ) : null;
            // Small view only: one chip per distinct capability working on this task or any of its descendants.
            const capabilityChips = layout.level === "small"
              ? descendantCapabilities(items, workingCaps, task.key).map((cap) => (
                  <span
                    key={cap}
                    data-testid="ai-task-capability"
                    className="rounded bg-blue-100 text-blue-800 dark:bg-blue-900 dark:text-blue-200 px-1.5 py-0.5 text-xs"
                  >
                    {cap}
                  </span>
                ))
              : null;
            const humanInputIcon = layout.level === "small" && (waitingForInput || task.waitingSince) ? (
              <WaitingIcon waitingSince={task.waitingSince} nowMs={nowMs} thresholdMinutes={waitingAlertMinutes} />
            ) : null;
            const rightGroup = (
              <span data-testid="ai-task-right-group" className="ml-auto flex flex-wrap items-center justify-end min-w-0 gap-1">
                {extraBadges}
                {capabilityChips}
                {pctLabel}
                {statusBadge}
                {buttons}
                {humanInputIcon}
              </span>
            );
            const workingDot = working ? (
              <span data-testid="ai-task-working-indicator" aria-hidden="true" title="Being worked on" className="inline-block h-2 w-2 shrink-0 animate-pulse rounded-full bg-blue-600" />
            ) : null;
            const openClass = "min-w-0 flex-1 text-left";
            const openProps = {
              type: "button",
              "aria-haspopup": "dialog",
              "aria-label": `Open ${task.key}: ${task.summary}`,
              title: "Open the task and its conversation",
              onClick: () => setDetailKey(task.key),
            };
            return (
            <li
              key={task.key}
              data-testid="ai-task-card"
              data-working={working ? "true" : "false"}
              data-child-working={childWorking ? "true" : "false"}
              data-backlog={backlog ? "true" : "false"}
              data-subtask={subtask ? "true" : undefined}
              style={subtask ? { marginLeft: `${depth * 1.5}rem` } : undefined}
              className={
                "rounded border-2 p-3 " +
                (subtask ? "border-l-4 " : "") +
                (backlog ? "border-dotted " : "") +
                (highlighted
                  ? "border-blue-600 ring-2 ring-blue-300"
                  : backlog
                    ? "border-slate-400 dark:border-slate-500"
                    : "border-slate-200 dark:border-slate-700")
              }
            >
              <div className="flex items-start justify-between gap-2">
              <div className="min-w-0 flex-1">
              {layout.level === "small" ? (
                <div data-testid="ai-task-line" className="flex flex-wrap items-center gap-x-2 gap-y-1">
                  {keyButton}
                  {workingDot}
                  <button {...openProps} data-testid="ai-task-open" className="min-w-0 break-words text-left text-sm">
                    {truncateTitle(task.summary, 20)}
                  </button>
                  {rightGroup}
                </div>
              ) : layout.level === "medium" ? (
                <>
                  <div className="flex items-start justify-between gap-2">
                    <div className="flex min-w-0 flex-row flex-wrap items-center gap-x-2 gap-y-1">
                      {keyButton}
                      {jiraLink}
                      {workingDot}
                    </div>
                    {rightGroup}
                  </div>
                  <button {...openProps} data-testid="ai-task-open" className="mt-1 block w-full text-left">
                    <p className="break-words text-sm">{task.summary}</p>
                  </button>
                  <div className="mt-1 flex items-end justify-between gap-2">
                    <button {...openProps} data-testid="ai-task-open-description" className={openClass}>
                      {task.description && (
                        <p className="line-clamp-3 whitespace-pre-line text-xs text-slate-500 dark:text-slate-400">
                          {task.description}
                        </p>
                      )}
                    </button>
                  </div>
                </>
              ) : (
                <>
              <div className="flex items-start justify-between gap-2">
                {/* Key with the Jira link next to it. The link is outside the open buttons (no link inside a button). */}
                <div className="flex min-w-0 flex-row flex-wrap items-center gap-x-2 gap-y-1">
                  {keyButton}
                  {jiraLink}
                </div>
                {rightGroup}
              </div>
              <div className="mt-1 flex items-end justify-between gap-2">
                <button
                  type="button"
                  data-testid="ai-task-open"
                  aria-haspopup="dialog"
                  aria-label={`Open ${task.key}: ${task.summary}`}
                  title="Open the task and its conversation"
                  onClick={() => setDetailKey(task.key)}
                  className="min-w-0 flex-1 text-left"
                >
                  <p className="break-words text-sm">{task.summary}</p>
                  {task.description && (
                    <p className="mt-1 line-clamp-3 whitespace-pre-line text-xs text-slate-500 dark:text-slate-400">
                      {task.description}
                    </p>
                  )}
                </button>
              </div>
                </>
              )}
              {layout.level !== "small" && task.subtaskTotal > 0 && (() => {
                const pct = subtaskPercent(task);
                const text = `${task.subtaskDone} of ${task.subtaskTotal} subtasks completed; progress ${pct}%`;
                const open = isSubtasksOpen(task, subtaskOverrides);
                return (
                  <div className="mt-2 flex items-center gap-2">
                    <span
                      data-testid="ai-task-subtask-badge"
                      title={text}
                      aria-label={text}
                      className={`rounded ${subtaskBadgeClass(task.subtaskDone, task.subtaskTotal, task.subtasks)} px-2 py-0.5 text-xs`}
                    >
                      ● {task.subtaskTotal} {task.subtaskTotal === 1 ? "subtask" : "subtasks"} · {pct}%
                    </span>
                    <button
                      type="button"
                      data-testid="ai-task-subtasks-toggle"
                      aria-expanded={open}
                      aria-label={open ? "Collapse subtasks" : "Expand subtasks"}
                      title={open ? "Collapse subtasks" : "Expand subtasks"}
                      onClick={() => toggleSubtasks(task)}
                      className="rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
                    >
                      <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className={"h-4 w-4 transition-transform " + (open ? "rotate-180" : "")}>
                        <path fillRule="evenodd" d="M5.23 7.21a.75.75 0 011.06.02L10 11.17l3.71-3.94a.75.75 0 111.08 1.04l-4.25 4.5a.75.75 0 01-1.08 0l-4.25-4.5a.75.75 0 01.02-1.06z" clipRule="evenodd" />
                      </svg>
                    </button>
                  </div>
                );
              })()}
              {layout.level !== "small" && task.subtaskTotal > 0 && (() => {
                // DFAI-354: collapsed shows no subtask list; expanded shows the short list (subtask cards stay hidden).
                if (!isSubtasksOpen(task, subtaskOverrides)) return null;
                const shown = task.subtasks ?? [];
                return shown.length > 0 ? (
                <ul data-testid="ai-task-subtasks" className="mt-2 space-y-1 border-t border-slate-200 pt-2 text-xs dark:border-slate-700">
                  {shown.map((sub) => (
                    <li key={sub.key} data-testid="ai-task-subtask" className="flex items-center justify-between gap-2">
                      <button
                        type="button"
                        onClick={() => setDetailKey(sub.key)}
                        className={"min-w-0 flex-1 break-words text-left hover:underline " + (sub.done ? "text-slate-500 line-through" : "")}
                      >
                        <span className="font-semibold">{sub.key}</span> {sub.summary}
                      </button>
                      {(sub.waitingSince || waitingForInputRule(sub.flags, approvalLabels, sparringState(sub.flags)?.awaitingUser)) && (
                        <WaitingIcon
                          waitingSince={sub.waitingSince}
                          nowMs={nowMs}
                          thresholdMinutes={waitingAlertMinutes}
                          testId="ai-task-subtask-human-input-icon"
                        />
                      )}
                      <span className={"shrink-0 rounded px-2 py-0.5 " + subtaskStatusClass(sub)}>{subtaskStatusLabel(sub, approvalLabels.mergeRequestedLabel, mergeRequestedKeys)}</span>
                    </li>
                  ))}
                </ul>
                ) : null;
              })()}
              </div>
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
              </div>
              {hasLabelIgnoreCase(task.labels, approvalLabels.clarificationLabel) && (
                <div className="mt-2">
                  <span className="text-xs font-semibold text-yellow-700 dark:text-yellow-300">Needs your answer</span>
                </div>
              )}
            </li>
            );
          })}
        </ul>
        </>
        );
      }}
    </Panel>
    {detailKey && (
      <TaskDetail
        taskKey={detailKey}
        reviewCounts={(() => {
          const t = (state.data ?? []).find((x) => x.key === detailKey);
          return t ? { reviewResolved: t.reviewResolved, reviewTotal: t.reviewTotal } : null;
        })()}
        working={workingKeys.has(String(detailKey).toLowerCase())}
        onClose={() => setDetailKey(null)}
        onOpenTask={setDetailKey}
        onChanged={state.reload}
      />
    )}
    </>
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
  const { isSelected } = useProjectSelection();
  const visibleAgents = useMemo(() => filterAgentsByProjects(agentState.agents, isSelected), [agentState.agents, isSelected]);
  const agentReloadRef = useRef(() => {});
  const reloadAgents = useCallback(() => agentReloadRef.current(), []);
  const [labelsVersion, setLabelsVersion] = useState(0);
  const handleLabelsSaved = () => setLabelsVersion(bumpVersion);
  // Known statuses for the status order editor: flow steps plus the statusKey of current tasks.
  const [knownStatuses, setKnownStatuses] = useState(() => collectKnownStatuses([], []));
  const headerRef = useRef(null);
  const mainRef = useRef(null);
  const navRef = useRef(null);
  const [activePage, setActivePage] = useState(null);
  useEffect(() => {
    if (activePage !== "config") return undefined;
    let cancelled = false;
    Promise.all([listFlowSteps().catch(() => []), request("/api/tasks/active-ai").catch(() => [])]).then(([steps, tasks]) => {
      if (cancelled) return;
      const taskList = Array.isArray(tasks) ? tasks : tasks?.items ?? tasks?.tasks ?? [];
      setKnownStatuses(collectKnownStatuses(Array.isArray(steps) ? steps : steps?.steps ?? [], taskList));
    });
    return () => {
      cancelled = true;
    };
  }, [activePage]);
  const { canEdit: canEditPages } = useAuth();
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
    <div className="flex h-screen overflow-hidden bg-slate-50 dark:bg-slate-950 text-slate-900 dark:text-slate-100">
      <SideMenu activePage={activePage} onSelect={setActivePage} navRef={navRef} />
      <div className="flex min-w-0 flex-1 flex-col">
      <header ref={headerRef} className="shrink-0 bg-slate-900 px-6 py-4 shadow lg:grid lg:grid-cols-[1fr_auto_1fr] lg:items-center lg:gap-4">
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
      <div data-testid="dashboard-scroll" className="min-h-0 flex-1 overflow-y-auto">
      <ErrorBoundary key={activePage ?? "home"}>
      {activePage &&pageRequiresLogin(activePage, canEditPages) ? (
        <main data-testid={`page-${activePage}`} className="p-6">
          <LoginPage theme={theme} onThemeChange={setTheme} />
          {activePage === "config" && (
            <div className="mt-6">
              <CollapsibleSection title="Projects" testId="config-section-projects">
                <ProjectsEditor canEdit={false} />
              </CollapsibleSection>
            </div>
          )}
        </main>
      ) : activePage ? (
        <main ref={mainRef} data-testid={`page-${activePage}`} className="p-6">
          {activePage === "analytics" && (
            <div className="flex flex-col gap-6">
              <ProjectSelector />
              <SolvedByProjectPanel labelsVersion={labelsVersion} resolvedTheme={resolvedTheme} />
            </div>
          )}
          {activePage === "agents" && (
            <AgentsPage
              agents={agentState.agents}
              nowMs={agentState.nowMs}
              error={agentState.error}
              reloadAgents={reloadAgents}
            />
          )}
          {activePage === "llmmodels" && <LlmModelsEditor />}
          {activePage === "rules" && <RulesEditor />}
          {activePage === "flow" && <FlowEditor />}
          {activePage === "config" && (
            <div className="flex flex-col gap-6">
              <CollapsibleSection title="Active statuses" testId="config-section-active-statuses">
                <ActiveStatusesEditor onCancel={() => setActivePage(null)} onSaved={() => setTasksVersion(bumpVersion)} />
              </CollapsibleSection>
              <CollapsibleSection title="Status order" testId="config-section-status-order">
                <StatusOrderEditor knownStatuses={knownStatuses} onCancel={() => setActivePage(null)} onSaved={() => setTasksVersion(bumpVersion)} />
              </CollapsibleSection>
              <CollapsibleSection title="Card labels" testId="config-section-card-labels">
                <CardLabelsEditor onCancel={() => setActivePage(null)} onSaved={handleLabelsSaved} />
              </CollapsibleSection>
              <CollapsibleSection title="AI labels" testId="config-section-ai-labels">
                <AiLabelsEditor onCancel={() => setActivePage(null)} onSaved={handleLabelsSaved} />
              </CollapsibleSection>
              <CollapsibleSection title="Projects" testId="config-section-projects">
                <ProjectsEditor canEdit={canEditPages} />
              </CollapsibleSection>
            </div>
          )}
        </main>
      ) : (
      <main ref={mainRef} className="grid min-h-full grid-cols-1 gap-6 p-6 xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]">
        <div data-testid="left-column" className="flex min-w-0 flex-col gap-6">
          <ProjectSelector />
          <AgentSlots
            agents={visibleAgents}
            nowMs={agentState.nowMs}
            error={agentState.error}
          />
        </div>
        {/* Middle column: the New task bar sticks to the bottom of the window while this column scrolls. */}
        <div data-testid="middle-column" className="flex min-w-0 flex-col gap-6">
          <ActiveAiTasksPanel labelsVersion={labelsVersion} tasksVersion={tasksVersion} agentState={agentState} />
          <div className="sticky bottom-0 z-10 mt-auto bg-slate-50 pb-2 pt-2 dark:bg-slate-950">
            <NewTaskBar onCreated={() => setTasksVersion(bumpVersion)} />
          </div>
        </div>
        <div className="space-y-6">
          <div className="hidden xl:block">
            <ModelOrbs agents={agentState.agents} nowMs={agentState.nowMs} />
          </div>
          <UsagePanel />
          <JiraIssuesPanel tasksVersion={tasksVersion} onChanged={() => setTasksVersion(bumpVersion)} />
          <CompletedTasks />
        </div>
      </main>
      )}
      </ErrorBoundary>
      </div>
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
  return (
    <ErrorBoundary key={loginOpen ? "login" : "dashboard"}>
      {loginOpen ? (
        <LoginPage theme={theme} onThemeChange={setTheme} />
      ) : (
        <Dashboard theme={theme} resolvedTheme={resolvedTheme} setTheme={setTheme} />
      )}
    </ErrorBoundary>
  );
}

export default function App() {
  return (
    <AuthProvider>
      <TeamNameProvider>
        <ProjectSelectionProvider>
          <AuthGate />
        </ProjectSelectionProvider>
      </TeamNameProvider>
    </AuthProvider>
  );
}
