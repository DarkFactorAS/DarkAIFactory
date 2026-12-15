import { useEffect, useMemo, useRef, useState } from "react";
import { apiFetch } from "./auth.jsx";
import { formatCost, formatDuration } from "./AgentMetrics.jsx";
import { groupCompletedDay } from "./completedDayGrouping.js";

function Metrics({ item }) {
  return (
    <span className="text-xs text-slate-500 dark:text-slate-400">
      AI time: {formatDuration(item.aiDurationMs)} · Cost: {formatCost(item.costUsd)}
    </span>
  );
}

// Local HH:mm of an ISO timestamp (date omitted: the overlay covers a single day).
function formatLocalTime(iso) {
  return new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hour12: false });
}

function MasterEntry({ master }) {
  const [open, setOpen] = useState(false);
  const count = master.subtasks.length;
  return (
    <li data-testid="completed-day-master" className="rounded border border-slate-200 p-3 dark:border-slate-700">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <span className="font-mono text-sm font-semibold">
          {master.key}{master.id ? <span className="ml-1 font-normal text-slate-500">(id {master.id})</span> : null}
          {master.completedAt ? (
            <time data-testid="completed-day-time" dateTime={master.completedAt} title={new Date(master.completedAt).toLocaleString()} className="ml-2 font-normal text-slate-500 dark:text-slate-400">{formatLocalTime(master.completedAt)}</time>
          ) : null}
        </span>
        <Metrics item={master} />
      </div>
      <div className="mt-1 font-medium">{master.title}</div>
      {master.description && (
        <div data-testid="completed-day-description" className="mt-1 max-h-40 overflow-y-auto whitespace-pre-wrap text-sm text-slate-700 dark:text-slate-300">
          {master.description}
        </div>
      )}
      {count > 0 && (
        <div className="mt-2">
          <button type="button" data-testid="completed-day-subtasks-toggle" aria-expanded={open} onClick={() => setOpen((o) => !o)}
            className="text-sm text-blue-600 hover:underline dark:text-blue-400">
            {open ? "Hide" : "Show"} {count} {count === 1 ? "subtask" : "subtasks"}
          </button>
          {open && (
            <ul className="mt-1 space-y-1 border-l border-slate-300 pl-3 dark:border-slate-600">
              {master.subtasks.map((s) => (
                <li key={s.key} data-testid="completed-day-subtask" className="text-sm">
                  <div className="flex flex-wrap items-baseline justify-between gap-2">
                    <span><span className="font-mono">{s.key}</span> {s.title}</span>
                    <Metrics item={s} />
                  </div>
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </li>
  );
}

// The local calendar `day` (yyyy-MM-dd) as actual UTC instants [start, end), using the browser's own
// time-zone rules, plus every UTC offset (minutes east of UTC) in effect during that day. On a DST
// transition day the offset changes, so a single fixed offset cannot describe the day.
export function localDayWindow(day) {
  const [y, m, d] = String(day).split("-").map(Number);
  const start = new Date(y, m - 1, d);
  const end = new Date(y, m - 1, d + 1);
  if (Number.isNaN(start.getTime()) || Number.isNaN(end.getTime())) return null;
  const offsets = [...new Set([-start.getTimezoneOffset(), -new Date(end.getTime() - 1).getTimezoneOffset()])];
  return { start: start.getTime(), end: end.getTime(), offsets };
}

// Merges the detail responses fetched for each offset of the day and keeps only masters completed within
// the actual local day [start, end), newest first (undated masters last), matching the chart's bucket.
export function mergeLocalDay(responses, bounds) {
  const seen = new Map();
  for (const list of responses) {
    for (const m of Array.isArray(list) ? list : []) {
      if (!m || typeof m !== "object" || seen.has(m.key)) continue;
      const t = typeof m.completedAt === "string" ? Date.parse(m.completedAt) : NaN;
      if (bounds && !Number.isNaN(t) && (t < bounds.start || t >= bounds.end)) continue;
      seen.set(m.key, m);
    }
  }
  const time = (m) => { const t = Date.parse(m.completedAt); return Number.isNaN(t) ? null : t; };
  return [...seen.values()].sort((a, b) => {
    const ta = time(a), tb = time(b);
    if ((ta == null) !== (tb == null)) return ta == null ? 1 : -1;
    if (ta !== tb) return tb - ta;
    return String(a.key).localeCompare(String(b.key), undefined, { sensitivity: "base" });
  });
}

// Fetches the detail for each offset in effect on the local day and merges them into that exact day.
function useCompletedDay(day, projectsParam) {
  const [state, setState] = useState({ data: null, loading: true, error: null });
  useEffect(() => {
    const bounds = localDayWindow(day);
    const offsets = bounds ? bounds.offsets : [null];
    const controller = new AbortController();
    let cancelled = false;
    setState({ data: null, loading: true, error: null });
    Promise.all(offsets.map((offset) => {
      const offsetParam = offset == null ? "" : `&utcOffsetMinutes=${offset}`;
      return apiFetch(`/api/tasks/completed/detail?day=${encodeURIComponent(day)}${offsetParam}${projectsParam}`,
        { signal: controller.signal })
        .then((response) => {
          if (!response.ok) throw new Error(`Request failed (${response.status})`);
          return response.json();
        });
    }))
      .then((responses) => { if (!cancelled) setState({ data: mergeLocalDay(responses, bounds), loading: false, error: null }); })
      .catch((error) => {
        if (cancelled || error.name === "AbortError") return;
        setState({ data: null, loading: false, error: error.message });
      });
    return () => { cancelled = true; controller.abort(); };
  }, [day, projectsParam]);
  return state;
}

// Modal listing the master tasks completed on `day` (yyyy-MM-dd). Closes on Escape and backdrop click.
// `projects` is the chart's selected project list; when non-empty the detail request is limited to it.
export default function CompletedDayOverlay({ day, onClose, projects }) {
  const projectsParam = projects?.length ? `&projects=${encodeURIComponent(projects.join(","))}` : "";
  const { data, loading, error } = useCompletedDay(day, projectsParam);
  const masters = useMemo(() => groupCompletedDay(data), [data]);

  // Keep the latest onClose in a ref so the Escape listener is registered only once.
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;
  const dialogRef = useRef(null);
  useEffect(() => {
    const dialog = dialogRef.current;
    const previouslyFocused = document.activeElement;
    // Move focus into the dialog when it opens.
    dialog?.focus();
    const focusable = () => Array.from(dialog?.querySelectorAll(
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])') ?? []);
    const onKey = (e) => {
      if (e.key === "Escape") { onCloseRef.current(); return; }
      if (e.key !== "Tab" || !dialog) return;
      // Contain the tab sequence inside the dialog.
      const items = focusable();
      if (items.length === 0) { e.preventDefault(); dialog.focus(); return; }
      const first = items[0];
      const last = items[items.length - 1];
      const active = document.activeElement;
      if (!dialog.contains(active) || active === dialog) {
        e.preventDefault();
        (e.shiftKey ? last : first).focus();
      } else if (e.shiftKey && active === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && active === last) {
        e.preventDefault();
        first.focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => {
      window.removeEventListener("keydown", onKey);
      // Restore focus to the element that opened the dialog.
      if (previouslyFocused instanceof HTMLElement) previouslyFocused.focus();
    };
  }, []);

  return (
    <div data-testid="completed-day-overlay" className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 p-4"
      onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <section ref={dialogRef} tabIndex={-1} role="dialog" aria-modal="true" aria-label={`Tasks completed ${day}`}
        className="w-full max-w-3xl rounded-lg bg-white p-4 shadow-xl focus:outline-none dark:bg-slate-900 dark:text-slate-100">
        <header className="mb-3 flex items-center justify-between">
          <h2 className="text-lg font-semibold">Completed {day}</h2>
          <button type="button" aria-label="Close" onClick={onClose} className="rounded px-2 py-0.5 text-lg leading-none hover:bg-slate-200 dark:hover:bg-slate-700">×</button>
        </header>
        {loading ? <p>Loading...</p>
          : error ? <p role="alert" className="text-red-600 dark:text-red-400">Failed to load: {error}</p>
          : masters.length === 0 ? <p>No master tasks completed</p>
          : <ul className="space-y-3">{masters.map((m) => <MasterEntry key={m.key} master={m} />)}</ul>}
      </section>
    </div>
  );
}
