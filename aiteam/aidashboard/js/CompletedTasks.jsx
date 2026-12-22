import { useMemo, useState } from "react";
import useApiData from "./useApiData.js";
import { POLL_INTERVAL_MS } from "./agentApi.js";
import { formatCost, formatDuration } from "./AgentMetrics.jsx";
import TaskDetail from "./TaskDetail.jsx";
import CompletedDayOverlay from "./CompletedDayOverlay.jsx";
import { jiraProjectOf } from "./JiraIssues.jsx";
import { useProjectSelection } from "./useProjectSelection.jsx";
import { bucketByIsoWeek, bucketByLocalDay, bucketByLocalMonth, truncateTitle } from "./completedTasksChart.js";

const CHART_HEIGHT_PX = 96;
const MIN_BAR_PX = 4;
const MIN_TARGET_PX = 32;

const SLOW_POLL_MS = 5 * 60 * 1000;

// Views in toggle order; nextLabel names the view the toggle button switches to.
const MODES = {
  days: { id: "days", range: "last7Days", pollMs: POLL_INTERVAL_MS, bucket: bucketByLocalDay, nextLabel: "Show last 7 weeks", currentSuffix: " (today)" },
  weeks: { id: "weeks", range: "last7Weeks", pollMs: SLOW_POLL_MS, bucket: bucketByIsoWeek, nextLabel: "Show last 7 months", currentSuffix: " (this week)" },
  months: { id: "months", range: "last7Months", pollMs: SLOW_POLL_MS, bucket: bucketByLocalMonth, nextLabel: "Show last 7 days", currentSuffix: " (this month)" },
};
const MODE_ORDER = ["days", "weeks", "months"];

function ModeIcon({ mode }) {
  const common = { "aria-hidden": "true", width: 18, height: 18, viewBox: "0 0 24 24", fill: "none", stroke: "currentColor", strokeWidth: 2, strokeLinecap: "round", strokeLinejoin: "round" };
  if (mode === "weeks") {
    return (
      <svg {...common}>
        <rect x="3" y="4" width="18" height="17" rx="2" />
        <path d="M3 9h18M8 2v4M16 2v4M7 13h10M7 17h10" />
      </svg>
    );
  }
  if (mode === "months") {
    return (
      <svg {...common}>
        <rect x="3" y="4" width="18" height="17" rx="2" />
        <path d="M3 9h18M8 2v4M16 2v4M9 9v12M15 9v12M3 15h18" />
      </svg>
    );
  }
  return (
    <svg {...common}>
      <rect x="3" y="4" width="18" height="17" rx="2" />
      <path d="M3 9h18M8 2v4M16 2v4" />
      <rect x="10" y="12" width="4" height="4" />
    </svg>
  );
}

const isReported = (v) => typeof v === "number" && Number.isFinite(v);

function barTooltip(bucket) {
  // Show N/A (not 0) when no task in the bucket reported the metric.
  const hasDuration = bucket.tasks.some((t) => isReported(t.aiDurationMs));
  const hasCost = bucket.tasks.some((t) => isReported(t.costUsd));
  return `AI time: ${formatDuration(hasDuration ? bucket.aiDurationMs : null)} · Cost: ${formatCost(hasCost ? bucket.costUsd : null)} · ${bucket.count} ${bucket.count === 1 ? "task" : "tasks"}`;
}

// Completed AI tasks as a bar chart of the last 7 local days, ISO weeks (Monday start) or months; a toggle
// button cycles days -> weeks -> months. Selecting a bar lists its task keys; "All tasks" is day view only.
// Public and read-only, so it renders for logged-out users too.
export default function CompletedTasks() {
  const [mode, setMode] = useState("days");
  const [selectedDayKey, setSelectedDayKey] = useState(null);
  const [detailKey, setDetailKey] = useState(null);
  const [overlayOpen, setOverlayOpen] = useState(false);
  const { isSelected, selected } = useProjectSelection();
  // Ask the server for the selected projects before loading completed tasks.
  const projectsParam = selected?.length ? `&projects=${encodeURIComponent(selected.join(","))}` : "";
  const m = MODES[mode];
  const isDays = mode === "days";
  const { data: allData, loading, error } = useApiData(`/api/tasks/completed?range=${m.range}${projectsParam}`, { pollMs: m.pollMs });
  const data = useMemo(() => allData?.filter((task) => isSelected(jiraProjectOf(task.key))) ?? null, [allData, isSelected]);
  const buckets = useMemo(() => (data ? m.bucket(data) : null), [data, m]);
  const total = buckets ? buckets.reduce((sum, b) => sum + b.count, 0) : 0;
  const maxCount = buckets ? Math.max(1, ...buckets.map((b) => b.count)) : 1;
  const selectedBucket = buckets?.find((b) => b.dateKey === selectedDayKey) ?? null;
  const cycleMode = () => {
    setMode(MODE_ORDER[(MODE_ORDER.indexOf(mode) + 1) % MODE_ORDER.length]);
    setSelectedDayKey(null);
    setOverlayOpen(false);
  };
  return (
    <section data-testid="completed-tasks" className="rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <div className="mb-3 flex items-center justify-between gap-2">
        <h2 className="text-lg font-semibold">
          Completed tasks
          {buckets && !error && (
            <span data-testid="completed-tasks-count" className="ml-2 font-normal text-slate-500 dark:text-slate-400">
              ({total})
            </span>
          )}
        </h2>
        <button
          type="button"
          data-testid="completed-range-toggle"
          data-mode={mode}
          aria-label={m.nextLabel}
          title={m.nextLabel}
          onClick={cycleMode}
          className="px-2 text-slate-600 hover:text-slate-900 dark:text-slate-300 dark:hover:text-white"
        >
          <ModeIcon mode={mode} />
        </button>
      </div>
      {loading && <p role="status" className="text-slate-500 dark:text-slate-400">Loading...</p>}
      {error && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          Unable to load data: {error}
        </p>
      )}
      {buckets && !error && (
        <div data-testid="completed-chart" className="flex items-end justify-between gap-2">
          {buckets.map((bucket) => {
            const active = bucket.dateKey === selectedDayKey;
            const height = bucket.count === 0
              ? MIN_BAR_PX
              : Math.max(MIN_BAR_PX, Math.round((bucket.count / maxCount) * CHART_HEIGHT_PX));
            return (
              <div
                key={bucket.dateKey}
                data-testid="completed-day-column"
                data-today={isDays && bucket.isToday ? "true" : undefined}
                aria-current={isDays && bucket.isToday ? "date" : undefined}
                className="flex flex-1 flex-col items-center gap-1"
              >
                <span className="text-xs text-slate-600 dark:text-slate-300">{bucket.count}</span>
                <button
                  type="button"
                  data-testid="completed-day-bar"
                  aria-label={`${bucket.label}${bucket.isToday ? m.currentSuffix : ""}: ${bucket.count} ${bucket.count === 1 ? "task" : "tasks"}`}
                  aria-pressed={active}
                  title={barTooltip(bucket)}
                  onClick={() => setSelectedDayKey(bucket.dateKey)}
                  style={{ height: `${Math.max(height, MIN_TARGET_PX)}px` }}
                  className="group flex w-full max-w-10 items-end"
                >
                  <span
                    aria-hidden="true"
                    style={{ height: `${height}px` }}
                    className={`block w-full rounded-t ${active
                      ? "bg-blue-600 dark:bg-blue-400"
                      : "bg-slate-300 group-hover:bg-slate-400 dark:bg-slate-600 dark:group-hover:bg-slate-500"}`}
                  />
                </button>
                <span
                  aria-hidden="true"
                  data-testid="completed-day-letter"
                  className={bucket.isToday
                    ? "text-xs font-bold text-blue-600 underline underline-offset-2 dark:text-blue-400"
                    : "text-xs font-medium text-slate-600 dark:text-slate-300"}
                >
                  {bucket.letter}
                </span>
              </div>
            );
          })}
        </div>
      )}
      {buckets && !error && selectedBucket && (
        <div data-testid="completed-day-panel" className="mt-4 border-t border-slate-200 pt-3 dark:border-slate-700">
          {isDays && (
            <button
              type="button"
              data-testid="completed-day-all-tasks"
              onClick={() => setOverlayOpen(true)}
              className="mb-2 text-sm text-blue-600 underline hover:text-blue-800 dark:text-blue-400 dark:hover:text-blue-300"
            >
              All tasks
            </button>
          )}
          <div className="mb-2 flex items-center justify-between gap-2">
            <h3 className="text-sm font-semibold">{selectedBucket.label}</h3>
            <button
              type="button"
              data-testid="completed-day-close"
              aria-label="Close list"
              onClick={() => setSelectedDayKey(null)}
              className="px-2 text-lg leading-none text-slate-600 hover:text-slate-900 dark:text-slate-300 dark:hover:text-white"
            >
              ×
            </button>
          </div>
          {selectedBucket.tasks.length === 0 ? (
            <p className="text-sm text-slate-500 dark:text-slate-400">No tasks</p>
          ) : (
            <ul data-testid="completed-tasks-list" className="divide-y divide-slate-200 dark:divide-slate-700">
              {selectedBucket.tasks.map((task) => (
                <li key={task.key} data-testid="completed-task-row" className="flex min-w-0 items-baseline gap-2 whitespace-nowrap py-2 text-sm">
                  <button
                    type="button"
                    data-testid="completed-task-key"
                    onClick={() => setDetailKey(task.key)}
                    className="font-semibold text-blue-600 underline hover:text-blue-800 dark:text-blue-400 dark:hover:text-blue-300"
                  >
                    {task.key}
                  </button>
                  <span data-testid="completed-task-title" title={task.summary ?? ""} className="text-slate-700 dark:text-slate-200">
                    {truncateTitle(task.summary)}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
      {isDays && overlayOpen && selectedBucket && (
        <CompletedDayOverlay day={selectedBucket.dateKey} projects={selected} onClose={() => setOverlayOpen(false)} />
      )}
      {detailKey && <TaskDetail taskKey={detailKey} readOnly onOpenTask={setDetailKey} onClose={() => setDetailKey(null)} />}
    </section>
  );
}
