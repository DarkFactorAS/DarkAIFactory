import { useEffect, useMemo, useState } from "react";
import { getStatusOrder, listFlowSteps, saveStatusOrder } from "./agentApi.js";
import { request } from "./TaskEditor.jsx";
import { collectKnownStatuses, mergeStatusOrder, reorderItem, statusOrderLabel } from "./statusOrder.js";

const btn = "rounded border border-slate-300 dark:border-slate-600 px-2 py-1 text-sm disabled:opacity-50";

// Inline editor for the order of statuses in the task list (status sort mode).
export default function StatusOrderEditor({ onSaved, onCancel, knownStatuses: knownStatusesProp = [] }) {
  const [fetchedStatuses, setFetchedStatuses] = useState([]);
  const [statusesLoaded, setStatusesLoaded] = useState(false);
  const [stored, setStored] = useState([]);
  const [items, setItems] = useState([]);
  const [orderLoaded, setLoaded] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [dirty, setDirty] = useState(false);

  async function load() {
    try {
      const data = await getStatusOrder();
      setStored(data.statuses ?? []);
      setDirty(false);
      setLoaded(true);
    } catch (e) {
      setError(e.message);
    }
  }

  useEffect(() => {
    load();
  }, []);

  // The flow/task statuses are loaded here so Save stays disabled until both sources are ready.
  useEffect(() => {
    let cancelled = false;
    Promise.all([listFlowSteps().catch(() => []), request("/api/tasks/active-ai").catch(() => [])]).then(([steps, tasks]) => {
      if (cancelled) return;
      const taskList = Array.isArray(tasks) ? tasks : tasks?.items ?? tasks?.tasks ?? [];
      setFetchedStatuses(collectKnownStatuses(Array.isArray(steps) ? steps : steps?.steps ?? [], taskList));
      setStatusesLoaded(true);
    });
    return () => {
      cancelled = true;
    };
  }, []);

  const loaded = orderLoaded && statusesLoaded;
  const knownStatuses = useMemo(() => [...knownStatusesProp, ...fetchedStatuses], [knownStatusesProp, fetchedStatuses]);

  // Until the user reorders, the list follows the stored order and the known statuses.
  const merged = useMemo(() => mergeStatusOrder(stored, knownStatuses), [stored, knownStatuses]);
  const list = dirty ? mergeStatusOrder(items, knownStatuses) : merged;

  function move(index, delta) {
    setItems(reorderItem(list, index, index + delta));
    setDirty(true);
  }

  async function run(statuses, after) {
    setBusy(true);
    setError(null);
    try {
      await saveStatusOrder(statuses);
      await after();
      onSaved();
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="mb-4 rounded border border-slate-200 dark:border-slate-700 p-3" data-testid="status-order-editor">
      <p className="mb-1 block text-sm font-semibold">Status order (status sort)</p>
      <ol className="flex flex-col gap-1">
        {list.map((key, i) => (
          <li key={key} className="flex items-center gap-2 text-sm" data-testid={`status-order-${key}`}>
            <span className="flex-1">{statusOrderLabel(key)}</span>
            <button type="button" aria-label={`Move ${statusOrderLabel(key)} up`} className={btn} disabled={!loaded || busy || i === 0} onClick={() => move(i, -1)}>
              Up
            </button>
            <button type="button" aria-label={`Move ${statusOrderLabel(key)} down`} className={btn} disabled={!loaded || busy || i === list.length - 1} onClick={() => move(i, 1)}>
              Down
            </button>
          </li>
        ))}
      </ol>
      <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">
        Tasks are listed in this order when sorting by status. Statuses not in the list come last.
      </p>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="mt-2 flex flex-wrap items-center gap-2">
        <button type="button" className={btn} disabled={!loaded || busy} onClick={() => run(list, async () => setStored(list) || setDirty(false))}>
          Save
        </button>
        <button type="button" className={btn} onClick={onCancel}>
          Cancel
        </button>
        <button type="button" className={btn} disabled={!loaded || busy} onClick={() => run([], load)}>
          Reset to default
        </button>
      </div>
    </div>
  );
}
