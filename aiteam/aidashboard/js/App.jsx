import { Bar, BarChart, Cell, Legend, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import useApiData from "./useApiData.js";
import TaskCard from "./TaskCard.jsx";
import WidgetDragHandle from "./WidgetDragHandle.jsx";
import ApprovalQueueDialog from "./ApprovalQueueDialog.jsx";
import { useTaskCardActions, useWaitingClock } from "./useTaskCardActions.js";
import { NewTaskBar, request } from "./TaskEditor.jsx";
import TaskDetail, { MergeButton, NeedsCloserLookBadge, hasFlag } from "./TaskDetail.jsx";
import AgentSlots from "./AgentSlots.jsx";
import AgentsPage from "./AgentsPage.jsx";
import ProjectSelector from "./ProjectSelector.jsx";
import FiltersSection from "./FiltersSection.jsx";
import ModelOrbs from "./ModelOrbs.jsx";
import CompletedTasks from "./CompletedTasks.jsx";
import ProjectLinks from "./ProjectLinks.jsx";
import { bumpVersion } from "./versionBump.js";
import ActiveStatusesEditor from "./ActiveStatusesEditor.jsx";
import StatusOrderEditor from "./StatusOrderEditor.jsx";
import { collectKnownStatuses } from "./statusOrder.js";
import CardLabelsEditor from "./CardLabelsEditor.jsx";
import AiLabelsEditor from "./AiLabelsEditor.jsx";
import TeamNameEditor from "./TeamNameEditor.jsx";
import AlertThresholdsEditor from "./AlertThresholdsEditor.jsx";
import SpeechLanguageEditor from "./SpeechLanguageEditor.jsx";
import { AuthProvider, useAuth } from "./auth.jsx";
import LoginPage from "./LoginPage.jsx";
import { pageForAuthState, pageRequiresLogin } from "./navPages.js";
import { ShutdownProvider, ShutdownStatus } from "./systemShutdown.jsx";
import { ToastProvider } from "./Toast.jsx";
import AppVersion from "./AppVersion.jsx";
import ErrorIcon from "./ErrorIcon.jsx";
import ErrorBoundary from "./ErrorBoundary.jsx";
import { POLL_INTERVAL_MS, PROVIDERS, agentLastError, agentsWithErrorForIssue, errorLines, getCardLabels, getStatusOrder, getWaitingAlertMinutes, listAgents, listFlowSteps, mergeTask, workingCapabilitiesByKey, workingIssueKeys } from "./agentApi.js";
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
import { splitBacklog } from "./backlogSplit.js";
import { createPortal } from "react-dom";
import { detailLevelLayout, truncateTitle } from "./cardDetailLevel.js";
import ProjectsEditor from "./ProjectsEditor.jsx";
import BacklogTemplateBar from "./BacklogTemplateBar.jsx";
import TaskTemplatesEditor from "./TaskTemplatesEditor.jsx";
import RulesEditor from "./RulesEditor.jsx";
import LlmModelsEditor from "./LlmModelsEditor.jsx";
import FlowEditor from "./FlowEditor.jsx";
import JiraIssuesPanel, { JiraLink, jiraProjectOf } from "./JiraIssues.jsx";
import UsagePanel from "./UsagePanel.jsx";
import ViewSettingsBar from "./ViewSettingsBar.jsx";
import useViewSettings from "./useViewSettings.js";
import useViewSettingsBarVisible from "./useViewSettingsBarVisible.js";
import { gridColumnsFor, hasVisibleLeft, hasVisibleRight, isWidgetVisible } from "./viewSettings.js";
import useWidgetLayout from "./useWidgetLayout.js";
import { DndContext, KeyboardSensor, PointerSensor, closestCenter, pointerWithin, useSensor, useSensors } from "@dnd-kit/core";
import { SortableContext, sortableKeyboardCoordinates, verticalListSortingStrategy } from "@dnd-kit/sortable";
import SortableWidget, { DroppableColumn } from "./SortableWidget.jsx";
import { moveWidget } from "./widgetLayout.js";
import LayoutResetSection from "./LayoutResetSection.jsx";
import SideMenu from "./SideMenu.jsx";
import LogsPage from "./LogsPage.jsx";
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
  const { canEdit } = useAuth();
  const [editingLabels, setEditingLabels] = useState(false);
  return (
    <Panel
      title="Tasks solved per project"
      state={state}
      emptyText="No solved tasks yet."
      actions={
        canEdit && (
          <button
            type="button"
            onClick={() => setEditingLabels((value) => !value)}
            className="rounded border border-slate-300 px-2 py-0.5 text-xs dark:border-slate-600"
          >
            Edit AI labels
          </button>
        )
      }
      before={
        editingLabels && (
          <div className="mb-3">
            <AiLabelsEditor
              onCancel={() => setEditingLabels(false)}
              onSaved={() => {
                setEditingLabels(false);
                state.reload();
              }}
            />
          </div>
        )
      }
    >
      {(allItems) => {
        const items = allItems.filter((item) => isSelected(item.project));
        const aiTotal = items.reduce((sum, item) => sum + (item.aiCount ?? 0), 0);
        const nonAiTotal = items.reduce((sum, item) => sum + (item.nonAiCount ?? 0), 0);
        return (
          <>
            <PieWithLegend
              title="Solved per project"
              testId="solved-project-chart"
              resolvedTheme={resolvedTheme}
              slices={items.map((item, index) => ({
                name: item.project,
                value: item.solvedCount ?? 0,
                color: PROJECT_COLORS[index % PROJECT_COLORS.length],
              }))}
            />
            <PieWithLegend
              title="AI vs non-AI"
              testId="solved-ai-pie"
              resolvedTheme={resolvedTheme}
              slices={[
                { name: "AI", value: aiTotal, color: AI_COLORS.ai },
                { name: "Non-AI", value: nonAiTotal, color: AI_COLORS.nonAi },
              ]}
            />
            <AiShareBarChart items={items} resolvedTheme={resolvedTheme} />
          </>
        );
      }}
    </Panel>
  );
}

const DEFAULT_CARD_LABELS = ["ai-approved", "aiagent-needs-clarification", "aiagent-ready-to-merge"];

const DEFAULT_APPROVAL_LABELS = {
  approvalLabel: "aiagent-awaiting-approval",
  approvedLabel: "aiagent-approved",
  mergeRequestedLabel: "aiagent-merge-requested",
  readyToMergeLabel: "aiagent-ready-to-merge",
  failureLabel: "aiagent-failed",
  needsCloserLookLabel: "aiagent-needs-closer-look",
  clarificationLabel: "aiagent-needs-clarification",
};

function ActiveAiTasksPanel({ labelsVersion, tasksVersion, agentState, detailLevel, sortMode, backlogHost }) {
  const { projects, isSelected } = useProjectSelection();
  // Hidden projects are excluded server-side so they cannot consume the endpoint's result cap.
  const excluded = projects.filter((key) => !isSelected(key));
  const activeUrl = excluded.length
    ? `/api/tasks/active-ai?exclude=${encodeURIComponent(excluded.join(","))}`
    : "/api/tasks/active-ai";
  const state = useApiData(activeUrl, { pollMs: POLL_INTERVAL_MS });
  useReloadOn(labelsVersion, state.reload);
  useReloadOn(tasksVersion, state.reload);
  const layout = detailLevelLayout(detailLevel);
  // DFAI-568: cards the user expanded from small to medium; in memory only, reset on detail-level change.
  const [expandedKeys, setExpandedKeys] = useState(() => new Set());
  const toggleExpanded = useCallback((key) => setExpandedKeys((prev) => {
    const next = new Set(prev);
    if (next.has(key)) next.delete(key); else next.add(key);
    return next;
  }), []);
  useEffect(() => {
    setExpandedKeys(new Set());
  }, [detailLevel]);
  const [detailKey, setDetailKey] = useState(null);
  const [approvalLabels, setApprovalLabels] = useState(DEFAULT_APPROVAL_LABELS);
  const [jiraBaseUrl, setJiraBaseUrl] = useState(null);
  const [cardLabels, setCardLabels] = useState(DEFAULT_CARD_LABELS);
  const [statusOrder, setStatusOrder] = useState([]);
  useEffect(() => {
    let cancelled = false;
    request("/api/tasks/config")
      .then((config) => {
        if (cancelled) return;
        setApprovalLabels({ ...DEFAULT_APPROVAL_LABELS, ...config });
        setJiraBaseUrl(config.jiraBaseUrl ?? null);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);
  useEffect(() => {
    let cancelled = false;
    getCardLabels()
      .then((body) => !cancelled && setCardLabels(body?.labels?.length ? body.labels : DEFAULT_CARD_LABELS))
      .catch(() => {});
    getStatusOrder()
      .then((body) => !cancelled && setStatusOrder(body?.statuses ?? []))
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [labelsVersion, tasksVersion]);
  const actions = useTaskCardActions({ tasks: state.data, mergeRequestedLabel: approvalLabels.mergeRequestedLabel, reload: state.reload });
  const waiting = useWaitingClock();
  const workingKeys = useMemo(() => workingIssueKeys(agentState.agents, agentState.nowMs), [agentState.agents, agentState.nowMs]);
  const workingCaps = useMemo(() => workingCapabilitiesByKey(agentState.agents, agentState.nowMs), [agentState.agents, agentState.nowMs]);
  return (
    <>
    <ApprovalQueueDialog {...actions.approvalDialog} />
    <Panel
      title="Active AI tasks"
      state={state}
      emptyText="No active AI tasks."
      bare
    >
      {(allItems) => {
        const visible = allItems.filter((task) => isSelected(task.projectKey ?? jiraProjectOf(task.key)));
        // DFAI-505: Backlog parent tasks are shown in the left-column panel instead of the center list.
        const { backlog, center: items } = splitBacklog(visible);
        const childWorkingKeys = ancestorsOfWorking(allItems, workingKeys);
        const renderCard = ({ task, depth }, list) => {
          const expanded = layout.level === "small" && expandedKeys.has(task.key);
          return (
          <TaskCard
            key={task.key}
            task={task}
            depth={depth}
            items={list}
            layout={expanded ? detailLevelLayout("medium") : layout}
            expanded={expanded}
            onToggleExpand={layout.level === "small" ? () => toggleExpanded(task.key) : undefined}
            working={workingKeys.has(String(task.key).toLowerCase())}
            childWorking={childWorkingKeys.has(String(task.key).toLowerCase())}
            approvalLabels={approvalLabels}
            cardLabels={cardLabels}
            jiraBaseUrl={jiraBaseUrl}
            workingCaps={workingCaps}
            agentState={agentState}
            actions={actions}
            waiting={waiting}
            onOpen={setDetailKey}
          />
          );
        };
        const ordered = (list) => groupByParent(sortTasks(list, sortMode, approvalLabels.mergeRequestedLabel, statusOrder), () => false);
        const backlogPanel = backlog.length > 0 && backlogHost
          ? createPortal(
              <ul className="space-y-3">{ordered(backlog).map((entry) => renderCard(entry, visible))}</ul>,
              backlogHost,
            )
          : null;
        return (
        <>
        {backlogPanel}
        {items.length === 0 ? (
          <p className="text-slate-500 dark:text-slate-400">
            {backlog.length > 0 ? "No other active AI tasks in the selected projects." : "No active AI tasks in the selected projects."}
          </p>
        ) : (
        <ul className="space-y-3">
          {ordered(items).map((entry) => renderCard(entry, items))}
        </ul>
        )}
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
  const { level: detailLevel, setLevel: setDetailLevel } = useCardDetailLevel();
  const { mode: sortMode, setMode: setSortMode } = useTaskSortMode();
  const [tasksVersion, setTasksVersion] = useState(0);
  const [backlogHost, setBacklogHost] = useState(null);
  const { title } = useTeamName();
  const disabledProviders = useApiData("/api/llm-providers/disabled", { pollMs: 60000 });
  const [agentState, setAgentState] = useState(() => ({
    agents: null,
    nowMs: Date.now(),
    fetchedAt: Date.now(),
    error: null,
  }));
  const { isSelected, selected } = useProjectSelection();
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
  const { visibility, toggle: toggleView, showAll: showAllViews } = useViewSettings();
  const { layout, setLayout, reset: resetWidgetLayout } = useWidgetLayout();
  const [dragging, setDragging] = useState(false);
  const dndSensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );
  // Prefer widget targets; use the column droppable only when the column has no widget to drop on.
  const widgetCollision = (args) => {
    const isColumn = (c) => String(c.id).startsWith("column-");
    const columns = args.droppableContainers.filter(isColumn);
    const widgets = args.droppableContainers.filter((c) => !isColumn(c) && c.id !== args.active.id);
    const columnHit = pointerWithin({ ...args, droppableContainers: columns })[0] ?? closestCenter({ ...args, droppableContainers: columns })[0];
    if (!columnHit) return closestCenter(args);
    const name = String(columnHit.id).slice("column-".length);
    const inColumn = widgets.filter((c) => (c.data?.current?.sortable?.containerId ?? (layout[name]?.includes(String(c.id)) ? name : null)) === name);
    const hits = inColumn.length > 0 ? closestCenter({ ...args, droppableContainers: inColumn }) : [];
    return hits.length > 0 ? hits : [columnHit];
  };
  const handleWidgetDragEnd = ({ active, over }) => {
    setDragging(false);
    if (!over) return;
    const overId = String(over.id);
    const columnMatch = /^column-(left|right)$/.exec(overId);
    const column = columnMatch ? columnMatch[1] : over.data?.current?.sortable?.containerId ?? (layout.left.includes(overId) ? "left" : "right");
    setLayout(moveWidget(layout, active.id, columnMatch ? null : overId, column));
  };
  const orbsAvailable = visibility.orbs && Array.isArray(disabledProviders.data) && PROVIDERS.some((p) => !disabledProviders.data.map((d) => String(d).trim().toLowerCase()).includes(p.toLowerCase()));
  // Whether a widget actually renders something (mirrors the checks in renderWidget).
  const widgetShown = (id) => {
    if (id === "orbs") return Boolean(orbsAvailable);
    if (id === "backlog") return selected.length > 0 && isWidgetVisible(visibility, "backlog");
    return isWidgetVisible(visibility, id);
  };
  const renderWidget = (id, { isLastInColumn }) => {
    switch (id) {
      case "filters":
        return visibility.filters && <FiltersSection
          sortMode={sortMode}
          setSortMode={setSortMode}
          detailLevel={detailLevel}
          setDetailLevel={setDetailLevel}
        />;
      case "agents":
        return visibility.agents && <AgentSlots
          agents={visibleAgents}
          nowMs={agentState.nowMs}
          error={agentState.error}
        />;
      case "backlog":
        return (
          <>
            {/* DFAI-654: the Backlog heading is always shown while a project is selected; the cards are portalled into backlog-host by ActiveAiTasksPanel (it owns the task data and actions). */}
            {selected.length > 0 && visibility.backlog && (
              <section data-testid="backlog-panel" aria-labelledby="backlog-heading" className="flex flex-col gap-3">
                <div className="flex items-center gap-1">
                  <WidgetDragHandle />
                  <h2 id="backlog-heading" className="text-sm font-semibold">Backlog</h2>
                </div>
                {visibility.templates && <BacklogTemplateBar onCreated={() => setTasksVersion(bumpVersion)} />}
                <div ref={setBacklogHost} data-testid="backlog-host" className="contents" />
              </section>
            )}
            {selected.length > 0 && !visibility.backlog && visibility.templates && (
              <div data-testid="templates-panel">
                <div className="flex items-start gap-1">
                  <WidgetDragHandle />
                  <BacklogTemplateBar onCreated={() => setTasksVersion(bumpVersion)} />
                </div>
              </div>
            )}
          </>
        );
      case "jira":
        // DFAI-686: Jira issues sit below the Backlog and above the model orbs by default.
        return visibility.jira && <JiraIssuesPanel tasksVersion={tasksVersion} onChanged={() => setTasksVersion(bumpVersion)} />;
      case "orbs":
        // DFAI-676: model orbs stick to the bottom of the window (desktop only) when last in their column. Fail closed: no orbs until the disabled-provider list is known.
        return orbsAvailable && (
          <div data-testid="model-orbs-dock" className={isLastInColumn ? "hidden xl:block sticky bottom-0 z-10 mt-auto bg-slate-50 pb-2 pt-2 dark:bg-slate-950" : "hidden xl:block"}>
            <div className="flex items-start gap-1">
              <WidgetDragHandle />
              <ModelOrbs disabledProviders={disabledProviders.data} agents={agentState.agents} nowMs={agentState.nowMs} theme={resolvedTheme} orbSize={80} />
            </div>
          </div>
        );
      case "usage":
        return visibility.usage && <UsagePanel />;
      case "completed":
        return visibility.completed && <CompletedTasks />;
      case "projectLinks":
        return visibility.projectLinks && <ProjectLinks />;
      default:
        return null;
    }
  };
  const renderColumn = (ids) => {
    const shown = ids.filter(widgetShown);
    return shown.map((id, index) => {
      const isLastInColumn = index === shown.length - 1;
      // The orbs dock sticks to the window bottom only when last in its column (desktop only).
      const className = id === "orbs" ? (isLastInColumn ? "hidden xl:flex sticky bottom-0 z-10 mt-auto" : "hidden xl:flex") : "";
      return (
        <SortableWidget key={id} id={id} className={className}>
          {renderWidget(id, { isLastInColumn })}
        </SortableWidget>
      );
    });
  };
  const { visible: viewSettingsBarVisible, toggle: toggleViewSettingsBar } = useViewSettingsBarVisible();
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
    if (pageForAuthState(activePage, canEditPages) !== activePage) setActivePage(null);
  }, [activePage, canEditPages]);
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
    <ShutdownStatus />
    <div className="flex h-screen overflow-hidden bg-slate-50 dark:bg-slate-950 text-slate-900 dark:text-slate-100">
      <SideMenu activePage={activePage} onSelect={setActivePage} navRef={navRef} theme={theme} onThemeChange={setTheme} viewSettingsVisible={viewSettingsBarVisible} onToggleViewSettings={toggleViewSettingsBar} />
      <div className="flex min-w-0 flex-1 flex-col">
      <header ref={headerRef} className="shrink-0 bg-white text-slate-900 border-b border-slate-200 dark:bg-slate-900 dark:text-white dark:border-slate-900 px-6 py-4 shadow lg:grid lg:grid-cols-[1fr_auto_1fr] lg:items-center lg:gap-4">
        <div className="mb-2 flex justify-center lg:mb-0 lg:justify-start">
        </div>
        <h1 className="text-2xl font-bold text-center">
          <button type="button" onClick={() => setActivePage(null)} className="focus:outline-none focus:ring-2 focus:ring-sky-400">
            {title}
          </button>
        </h1>
        <div className="mt-1 flex justify-center lg:mt-0 lg:justify-end">
          <AppVersion />
        </div>
      </header>
      {activePage === null && viewSettingsBarVisible && <ViewSettingsBar visibility={visibility} onToggle={toggleView} onShowAll={showAllViews} />}
      <div data-testid="dashboard-scroll" className="min-h-0 flex-1 overflow-y-auto">
      <ErrorBoundary key={activePage ?? "home"}>
      {activePage &&pageRequiresLogin(activePage, canEditPages) ? (
        <main data-testid={`page-${activePage}`} className="p-6">
          <LoginPage theme={theme} onThemeChange={setTheme} />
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
          {activePage === "logs" && <LogsPage />}
          {activePage === "config" && (
            <div className="flex flex-col gap-6">
              <CollapsibleSection title="Team name" testId="config-section-team-name">
                <TeamNameEditor />
              </CollapsibleSection>
              <CollapsibleSection title="Alerts" testId="config-section-alerts">
                <AlertThresholdsEditor />
              </CollapsibleSection>
              <CollapsibleSection title="Speech" testId="config-section-speech">
                <SpeechLanguageEditor />
              </CollapsibleSection>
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
              <CollapsibleSection title="Task templates" testId="config-section-task-templates">
                <TaskTemplatesEditor canEdit={canEditPages} />
              </CollapsibleSection>
              <CollapsibleSection title="Layout" testId="config-section-layout">
                <LayoutResetSection onReset={resetWidgetLayout} />
              </CollapsibleSection>
            </div>
          )}
        </main>
      ) : (
      <DndContext
        sensors={dndSensors}
        collisionDetection={widgetCollision}
        onDragStart={() => setDragging(true)}
        onDragCancel={() => setDragging(false)}
        onDragEnd={handleWidgetDragEnd}
      >
      <main ref={mainRef} className={"grid min-h-full grid-cols-1 gap-6 p-6 " + (dragging ? "xl:grid-cols-[minmax(20rem,1fr)_2fr_minmax(20rem,1fr)]" : gridColumnsFor(visibility, layout))}>
        {(dragging || hasVisibleLeft(visibility, layout)) && (
        <DroppableColumn column="left" testId="left-column">
          <SortableContext id="left" items={layout.left.filter(widgetShown)} strategy={verticalListSortingStrategy}>
            {renderColumn(layout.left)}
          </SortableContext>
        </DroppableColumn>
        )}
        {/* Middle column: locked; the New task bar sticks to the bottom of the window while this column scrolls. */}
        <div data-testid="middle-column" className="flex min-w-0 flex-col gap-6">
          <ActiveAiTasksPanel labelsVersion={labelsVersion} tasksVersion={tasksVersion} agentState={agentState} detailLevel={detailLevel} sortMode={sortMode} backlogHost={backlogHost} />
          <div className="sticky bottom-0 z-10 mt-auto bg-slate-50 pb-2 pt-2 dark:bg-slate-950">
            <NewTaskBar onCreated={() => setTasksVersion(bumpVersion)} />
          </div>
        </div>
        {(dragging || hasVisibleRight(visibility, layout)) && (
        <DroppableColumn column="right" testId="right-column">
          <SortableContext id="right" items={layout.right.filter(widgetShown)} strategy={verticalListSortingStrategy}>
            {renderColumn(layout.right)}
          </SortableContext>
        </DroppableColumn>
        )}
      </main>
      </DndContext>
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
          <ShutdownProvider>
            <ToastProvider>
              <AuthGate />
            </ToastProvider>
          </ShutdownProvider>
        </ProjectSelectionProvider>
      </TeamNameProvider>
    </AuthProvider>
  );
}