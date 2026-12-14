import { useEffect, useMemo, useRef, useState } from "react";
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

  const [dragIndex, setDragIndex] = useState(null);
  const [overIndex, setOverIndex] = useState(null);
  const handleRefs = useRef(new Map());
  const focusKey = useRef(null);

  // Keep focus on the moved item after a keyboard reorder.
  useEffect(() => {
    if (focusKey.current != null) {
      handleRefs.current.get(focusKey.current)?.focus();
      focusKey.current = null;
    }
  });

  function moveTo(from, to) {
    const next = reorderItem(list, from, to);
    if (next === list) return;
    setItems(next);
    setDirty(true);
  }

  function clearDrag() {
    setDragIndex(null);
    setOverIndex(null);
  }

  function onKeyDown(e, index, key) {
    if (!e.altKey || (e.key !== "ArrowUp" && e.key !== "ArrowDown")) return;
    e.preventDefault();
    const to = index + (e.key === "ArrowUp" ? -1 : 1);
    if (to < 0 || to >= list.length) return;
    focusKey.current = key;
    moveTo(index, to);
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
      <p className="mb-1 text-xs text-slate-500 dark:text-slate-400">Drag to reorder. Keyboard: Alt+Up / Alt+Down.</p>
      <ol className="flex flex-col gap-1" aria-label="Status order">
        {list.map((key, i) => {
          const label = statusOrderLabel(key);
          const canDrag = loaded && !busy;
          const showOver = dragIndex !== null && overIndex === i && dragIndex !== i;
          const indicator = showOver ? (dragIndex < i ? "border-b-2 border-b-blue-500" : "border-t-2 border-t-blue-500") : "";
          return (
            <li
              key={key}
              draggable={canDrag}
              aria-label={`${label}, position ${i + 1} of ${list.length}`}
              className={`flex items-center gap-2 rounded border border-transparent px-1 text-sm ${canDrag ? "cursor-grab" : ""} ${dragIndex === i ? "opacity-50" : ""} ${indicator}`}
              data-testid={`status-order-${key}`}
              onDragStart={(e) => {
                setDragIndex(i);
                e.dataTransfer.effectAllowed = "move";
                e.dataTransfer.setData("text/plain", key);
              }}
              onDragOver={(e) => {
                if (dragIndex === null) return;
                e.preventDefault();
                e.dataTransfer.dropEffect = "move";
                if (overIndex !== i) setOverIndex(i);
              }}
              onDrop={(e) => {
                e.preventDefault();
                if (dragIndex !== null) moveTo(dragIndex, i);
                clearDrag();
              }}
              onDragEnd={clearDrag}
            >
              <button
                type="button"
                ref={(el) => {
                  if (el) handleRefs.current.set(key, el);
                  else handleRefs.current.delete(key);
                }}
                aria-label={`Reorder ${label}. Drag, or press Alt+Up / Alt+Down to move.`}
                className="cursor-grab select-none px-1 text-slate-500 disabled:cursor-default"
                disabled={!canDrag}
                onKeyDown={(e) => onKeyDown(e, i, key)}
              >
                <span aria-hidden="true">⠿</span>
              </button>
              <span className="flex-1">{label}</span>
            </li>
          );
        })}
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
