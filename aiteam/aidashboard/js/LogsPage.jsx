import { useCallback, useEffect, useRef, useState } from "react";
import { listLogLevels, listLogs } from "./logApi.js";

const PAGE_SIZE = 50;
const DEBOUNCE_MS = 300;
const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";
const EMPTY = { id: "", loglevel: "", groupname: "", message: "", createdFrom: "", createdTo: "" };
const EMPTY_TEXT = { id: "", groupname: "", message: "" };

export default function LogsPage() {
  const [typed, setTyped] = useState(EMPTY_TEXT);
  const [applied, setApplied] = useState(EMPTY);
  const [page, setPage] = useState(1);
  const [levels, setLevels] = useState([]);
  const [data, setData] = useState({ items: [], total: 0 });
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState(null);
  const [levelError, setLevelError] = useState(null);
  const [reload, setReload] = useState(0);
  const timer = useRef(null);
  const pendingText = useRef(EMPTY_TEXT);

  useEffect(() => {
    listLogLevels().then(setLevels).catch((e) => setLevelError(e.message));
    return () => clearTimeout(timer.current);
  }, []);

  const rangeError =
    applied.createdFrom && applied.createdTo && applied.createdFrom > applied.createdTo
      ? "From must not be later than To."
      : null;

  useEffect(() => {
    if (rangeError) {
      setLoading(false);
      return undefined;
    }
    let cancelled = false;
    setLoading(true);
    listLogs({ page, pageSize: PAGE_SIZE, ...applied })
      .then((result) => {
        if (cancelled) return;
        setData({ items: result.items ?? [], total: result.total ?? 0 });
        setError(null);
      })
      .catch((e) => !cancelled && setError(e.message))
      .finally(() => !cancelled && setLoading(false));
    return () => {
      cancelled = true;
    };
  }, [page, applied, reload, rangeError]);

  const changeText = useCallback((key, value) => {
    pendingText.current = { ...pendingText.current, [key]: value };
    setTyped(pendingText.current);
    clearTimeout(timer.current);
    timer.current = setTimeout(() => {
      setApplied((a) => ({ ...a, ...pendingText.current }));
      setPage(1);
      timer.current = null;
    }, DEBOUNCE_MS);
  }, []);

  const clearTimers = () => {
    clearTimeout(timer.current);
    timer.current = null;
  };

  const changeImmediate = (key, value) => {
    setApplied((a) => ({ ...a, [key]: value }));
    setPage(1);
  };

  const clear = () => {
    clearTimers();
    pendingText.current = EMPTY_TEXT;
    setTyped(EMPTY_TEXT);
    setApplied(EMPTY);
    setPage(1);
  };

  const totalPages = Math.max(1, Math.ceil(data.total / PAGE_SIZE));

  return (
    <div data-testid="logs-page" className="space-y-3 p-2">
      <div data-testid="logs-filters" className="grid grid-cols-1 gap-2 sm:grid-cols-3 lg:grid-cols-6">
        <label className="text-xs">
          ID
          <input data-testid="logs-filter-id" className={inputClass} value={typed.id}
            onChange={(e) => changeText("id", e.target.value)} />
        </label>
        <label className="text-xs">
          Level
          <select data-testid="logs-filter-level" className={inputClass} value={applied.loglevel}
            onChange={(e) => changeImmediate("loglevel", e.target.value)}>
            <option value="">All</option>
            {levels.map((l) => (
              <option key={l.value} value={l.value}>{l.name}</option>
            ))}
          </select>
        </label>
        <label className="text-xs">
          Group
          <input data-testid="logs-filter-group" className={inputClass} value={typed.groupname}
            onChange={(e) => changeText("groupname", e.target.value)} />
        </label>
        <label className="text-xs">
          Message
          <input data-testid="logs-filter-message" className={inputClass} value={typed.message}
            onChange={(e) => changeText("message", e.target.value)} />
        </label>
        <label className="text-xs">
          From
          <input type="datetime-local" step="1" data-testid="logs-filter-from" className={inputClass}
            value={applied.createdFrom} onChange={(e) => changeImmediate("createdFrom", e.target.value)} />
        </label>
        <label className="text-xs">
          To
          <input type="datetime-local" step="1" data-testid="logs-filter-to" className={inputClass}
            value={applied.createdTo} onChange={(e) => changeImmediate("createdTo", e.target.value)} />
        </label>
      </div>
      <div className="flex gap-2">
        <button type="button" data-testid="logs-clear-filters" className={buttonClass} onClick={clear}>
          Clear filters
        </button>
        <button type="button" data-testid="logs-refresh" className={buttonClass} onClick={() => setReload((n) => n + 1)}>
          Refresh
        </button>
      </div>
      {rangeError && (
        <p data-testid="logs-range-error" role="alert" className="text-xs text-red-700 dark:text-red-300">{rangeError}</p>
      )}
      {levelError && (
        <div data-testid="logs-level-error" role="alert"
          className="rounded border border-red-300 bg-red-50 p-2 text-sm text-red-800 dark:border-red-800 dark:bg-red-950 dark:text-red-200">
          {`Failed to load levels: ${levelError}`}
        </div>
      )}
      {error && (
        <div data-testid="logs-error" role="alert"
          className="rounded border border-red-300 bg-red-50 p-2 text-sm text-red-800 dark:border-red-800 dark:bg-red-950 dark:text-red-200">
          {error}
        </div>
      )}
      {loading && <p className="text-xs text-slate-500">Loading…</p>}
      <div className="overflow-x-auto">
        <table data-testid="logs-table" className="w-full text-left text-sm">
          <thead>
            <tr className="border-b border-slate-300 dark:border-slate-600">
              <th className="p-1">ID</th>
              <th className="p-1">Created</th>
              <th className="p-1">Level</th>
              <th className="p-1">Group</th>
              <th className="p-1">Message</th>
            </tr>
          </thead>
          <tbody>
            {data.items.map((row) => (
              <tr key={row.id} data-testid="logs-row" className="border-b border-slate-200 align-top dark:border-slate-700">
                <td className="p-1">{row.id}</td>
                <td className="whitespace-nowrap p-1">{String(row.created).replace("T", " ")}</td>
                <td className="p-1">{row.levelName}</td>
                <td className="p-1">{row.groupName}</td>
                <td className="whitespace-pre-wrap break-words p-1">{row.message}</td>
              </tr>
            ))}
          </tbody>
        </table>
        {!loading && !data.items.length && <p className="p-2 text-sm text-slate-500">No log entries.</p>}
      </div>
      <div data-testid="logs-pager" className="flex items-center gap-2 text-xs">
        <button type="button" className={buttonClass} disabled={page <= 1} onClick={() => setPage(1)}>First</button>
        <button type="button" className={buttonClass} disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</button>
        <span>{`Page ${page} of ${totalPages} (${data.total} entries)`}</span>
        <button type="button" className={buttonClass} disabled={page >= totalPages} onClick={() => setPage(page + 1)}>Next</button>
        <button type="button" className={buttonClass} disabled={page >= totalPages} onClick={() => setPage(totalPages)}>Last</button>
      </div>
    </div>
  );
}
