import { useMemo, useState } from "react";
import useApiData from "./useApiData.js";
import { POLL_INTERVAL_MS } from "./agentApi.js";
import { MetricsRangeToggle, formatCost, formatDuration } from "./AgentMetrics.jsx";
import TaskDetail from "./TaskDetail.jsx";
import { JiraLink, jiraProjectOf, useJiraBaseUrl } from "./JiraIssues.jsx";
import { useProjectSelection } from "./useProjectSelection.jsx";

const COMPLETED_RANGES = [
  ["last24Hours", "24h", "Last 24 hours"],
  ["last7Days", "7d", "Last 7 days"],
];

export const MAX_TITLE_LENGTH = 20;
// Number of tasks that are always visible; the rest sit behind the "Show more" toggle.
export const VISIBLE_TASK_COUNT = 5;

// Trims the task title and caps it at `max` characters; appends "..." when it was cut.
export function truncateTitle(summary, max = MAX_TITLE_LENGTH) {
  const chars = Array.from((summary ?? "").trim());
  return chars.length <= max ? chars.join("") : `${chars.slice(0, max).join("")}...`;
}

function TaskRow({ task, jiraBaseUrl, onOpen }) {
  return (
    <li
      data-testid="completed-task-row"
      className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1 py-2 text-sm"
    >
      <div className="min-w-0">
        <span className="font-semibold" title={task.summary}>
          {task.key}
          <button
            type="button"
            data-testid="completed-task-info"
            aria-label={`View details of ${task.key}`}
            title="View details"
            onClick={() => onOpen(task.key)}
            className="ml-2 inline-flex h-5 w-5 items-center justify-center rounded-full border border-slate-400 align-middle text-xs font-semibold text-slate-600 hover:bg-slate-100 dark:border-slate-500 dark:text-slate-300 dark:hover:bg-slate-700"
          >
            i
          </button>
          {task.jiraKey && <JiraLink baseUrl={jiraBaseUrl} jiraKey={task.jiraKey} className="ml-2" />}
          {task.wontFix && (
            <span
              data-testid="completed-task-wontfix"
              className="ml-2 rounded px-1.5 py-0.5 text-xs font-semibold bg-red-100 text-red-700 dark:bg-red-900/40 dark:text-red-300"
            >
              Wont Fix
            </span>
          )}
          {truncateTitle(task.summary) && (
            <span className="ml-2 font-normal text-slate-600 dark:text-slate-300">
              {truncateTitle(task.summary)}
            </span>
          )}
        </span>
        <div className="truncate text-xs text-slate-600 dark:text-slate-300">
          {task.agents.join(", ")}
        </div>
      </div>
      <div
        className="whitespace-nowrap text-right text-xs text-slate-600 dark:text-slate-300"
        title={`Wall-clock time: ${formatDuration(task.wallClockMs)}`}
      >
        <div>Cost: {formatCost(task.costUsd)}</div>
        <div>AI time: {formatDuration(task.aiDurationMs)}</div>
      </div>
    </li>
  );
}

// Recently completed tasks that AI agents touched: key, total cost, AI time and agent names.
// Public and read-only, so it renders for logged-out users too.
export default function CompletedTasks() {
  const [range, setRange] = useState("last24Hours");
  const [expanded, setExpanded] = useState(false);
  const [detailKey, setDetailKey] = useState(null);
  const jiraBaseUrl = useJiraBaseUrl();
  const changeRange = (next) => {
    setRange(next);
    setExpanded(false);
  };
  const { isSelected, selected } = useProjectSelection();
  // Ask the server for the selected projects so its candidate cap applies per selection, not globally.
  const projectsParam = selected?.length ? `&projects=${encodeURIComponent(selected.join(","))}` : "";
  const { data: allData, loading, error } = useApiData(`/api/tasks/completed?range=${range}${projectsParam}`, { pollMs: POLL_INTERVAL_MS });
  const data = useMemo(() => allData?.filter((task) => isSelected(jiraProjectOf(task.key))) ?? null, [allData, isSelected]);
  const extra = data ? data.slice(VISIBLE_TASK_COUNT) : [];
  return (
    <section data-testid="completed-tasks" className="rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <div className="mb-3 flex items-center justify-between gap-2">
        <h2 className="text-lg font-semibold">
          Completed tasks
          {data && !error && (
            <span data-testid="completed-tasks-count" className="ml-2 font-normal text-slate-500 dark:text-slate-400">
              ({data.length})
            </span>
          )}
        </h2>
        <MetricsRangeToggle
          range={range}
          onChange={changeRange}
          options={COMPLETED_RANGES}
          testId="completed-tasks-range-toggle" />
      </div>
      {loading && <p role="status" className="text-slate-500 dark:text-slate-400">Loading...</p>}
      {error && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          Unable to load data: {error}
        </p>
      )}
      {data && data.length === 0 && (
        <p className="text-slate-500 dark:text-slate-400">{range === "last7Days" ? "No completed AI tasks in the last 7 days." : "No completed AI tasks in the last 24 hours."}</p>
      )}
      {data && data.length > 0 && (
        <ul data-testid="completed-tasks-list" className="divide-y divide-slate-200 dark:divide-slate-700">
          {data.slice(0, VISIBLE_TASK_COUNT).map((task) => (
            <TaskRow key={task.key} task={task} jiraBaseUrl={jiraBaseUrl} onOpen={setDetailKey} />
          ))}
        </ul>
      )}
      {data && extra.length > 0 && (
        <>
          {expanded && (
            <ul
              id="completed-tasks-more"
              data-testid="completed-tasks-more"
              className="divide-y divide-slate-200 border-t border-slate-200 dark:divide-slate-700 dark:border-slate-700"
            >
              {extra.map((task) => (
                <TaskRow key={task.key} task={task} jiraBaseUrl={jiraBaseUrl} onOpen={setDetailKey} />
              ))}
            </ul>
          )}
          <button
            type="button"
            data-testid="completed-tasks-toggle"
            aria-expanded={expanded}
            aria-controls={expanded ? "completed-tasks-more" : undefined}
            onClick={() => setExpanded((v) => !v)}
            className="mt-2 flex items-center gap-2 text-sm text-slate-600 dark:text-slate-300"
          >
            <svg
              aria-hidden="true"
              viewBox="0 0 20 20"
              fill="currentColor"
              className={`h-4 w-4 transition-transform ${expanded ? "rotate-90" : ""}`}
            >
              <path d="M7 4l6 6-6 6V4z" />
            </svg>
            {expanded ? "Show less" : `Show ${extra.length} more`}
          </button>
        </>
      )}
      {detailKey && <TaskDetail taskKey={detailKey} readOnly onClose={() => setDetailKey(null)} />}
    </section>
  );
}
