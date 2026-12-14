import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors } from "@dnd-kit/core";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import AgentEditorDialog from "./AgentEditorDialog.jsx";
import AgentMetrics from "./AgentMetrics.jsx";
import ErrorIcon from "./ErrorIcon.jsx";
import { useAuth } from "./auth.jsx";
import {
  POLL_INTERVAL_MS,
  agentLastError,
  compareAgents,
  deleteAgent,
  errorLines,
  listAgentMetrics,
  saveAgentOrder,
  statusLabel,
} from "./agentApi.js";
import { METRIC_RANGES, enabledCapabilities, pageStatusText } from "./agentsPage.js";

function badgeColors(label) {
  if (label === "Disabled") return "bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200";
  if (label === "Offline") return "bg-red-100 text-red-800 dark:bg-red-900 dark:text-red-200";
  return "bg-slate-100 dark:bg-slate-700";
}

function AgentRow({ agent, metrics, nowMs, canEdit, busy, confirming, onEdit, onAskDelete, onCancelDelete, onDelete }) {
  const label = pageStatusText(statusLabel(agent, nowMs));
  const lastError = agentLastError(agent, nowMs);
  const capabilities = enabledCapabilities(agent);
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } = useSortable({
    id: agent.id,
    disabled: !canEdit,
  });
  const style = { transform: CSS.Transform.toString(transform), transition, opacity: isDragging ? 0.6 : undefined };
  return (
    <li
      ref={setNodeRef}
      style={style}
      data-testid="agents-page-row"
      className="rounded border-2 border-slate-200 p-3 text-sm dark:border-slate-700"
    >
      <div className="flex items-start justify-between gap-2">
        <span className="flex items-center gap-1 font-semibold">
          {canEdit && (
            <button
              type="button"
              ref={setActivatorNodeRef}
              data-testid="agent-drag-handle"
              aria-label={`Reorder ${agent.name}`}
              className="cursor-grab touch-none rounded px-1 font-normal text-slate-500"
              {...attributes}
              {...listeners}
            >
              ⠿
            </button>
          )}
          {agent.name}
          {lastError && <ErrorIcon label={`${agent.name} error`} lines={errorLines(lastError)} className="font-normal" />}
        </span>
        <span data-testid="agent-status" className={"rounded px-2 py-0.5 text-xs " + badgeColors(label)}>
          {label}
        </span>
      </div>
      <p className="text-slate-600 dark:text-slate-300">{agent.role}</p>
      <p className="text-xs text-slate-500 dark:text-slate-400">
        {agent.llmProvider} / {agent.llmModel || "default"}
      </p>
      <p className="text-xs text-slate-500 dark:text-slate-400">Container: {agent.container || "none"}</p>
      <p className="text-xs text-slate-500 dark:text-slate-400">Projects: {(agent.projects ?? []).join(", ") || "none"}</p>
      <div className="mt-1 flex flex-wrap gap-1">
        {capabilities.length === 0 && <span className="text-xs text-slate-500 dark:text-slate-400">No capabilities</span>}
        {capabilities.map((c) => (
          <span key={c} className="rounded bg-blue-100 px-2 py-0.5 text-xs dark:bg-blue-900">
            {c}
          </span>
        ))}
      </div>
      <div className="mt-2 grid grid-cols-1 gap-x-4 sm:grid-cols-2">
        {METRIC_RANGES.map(([range, title]) => (
          <div key={range} data-testid={`agent-metrics-${range}`}>
            <div className="text-xs font-semibold">{title}</div>
            {metrics ? (
              <AgentMetrics metrics={metrics} range={range} />
            ) : (
              <p className="mt-2 text-xs text-slate-500 dark:text-slate-400">No metrics</p>
            )}
          </div>
        ))}
      </div>
      {canEdit && (
        <div className="mt-2 flex flex-wrap items-center gap-2">
          {confirming ? (
            <>
              <span role="alert" className="text-xs">
                Delete {agent.name}?
              </span>
              <button
                type="button"
                data-testid="agent-delete-confirm"
                disabled={busy}
                onClick={() => onDelete(agent)}
                className="rounded border border-red-600 px-2 py-0.5 text-xs text-red-600 dark:border-red-400 dark:text-red-400"
              >
                Confirm delete
              </button>
              <button type="button" disabled={busy} onClick={onCancelDelete} className="rounded border px-2 py-0.5 text-xs">
                Cancel
              </button>
            </>
          ) : (
            <>
              <button type="button" onClick={() => onEdit(agent)} className="rounded border px-2 py-0.5 text-xs">
                Edit
              </button>
              <button
                type="button"
                onClick={() => onAskDelete(agent)}
                className="rounded border px-2 py-0.5 text-xs text-red-600 dark:text-red-400"
              >
                Delete
              </button>
            </>
          )}
        </div>
      )}
    </li>
  );
}

// Lists all agents with their details and all-time + 7-day metrics side by side, with add/edit/delete.
export default function AgentsPage({ agents, nowMs, error, reloadAgents }) {
  const { canEdit } = useAuth();
  const [metrics, setMetrics] = useState({});
  const [editorState, setEditor] = useState(null); // null | { agent }
  const [confirmId, setConfirmId] = useState(null);
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState(null);
  const editor = canEdit ? editorState : null;
  const [localOrder, setLocalOrder] = useState(null); // optimistic id order while/after a drag
  const savingOrder = useRef(false); // serializes reorder saves: ignore drags while one is pending
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );

  useEffect(() => {
    setLocalOrder(null);
  }, [agents]);

  const sortedAgents = useMemo(() => {
    if (!agents) return [];
    const sorted = [...agents].sort(compareAgents);
    if (!localOrder) return sorted;
    const rank = new Map(localOrder.map((id, i) => [id, i]));
    return sorted.sort((a, b) => (rank.get(a.id) ?? Infinity) - (rank.get(b.id) ?? Infinity));
  }, [agents, localOrder]);

  async function handleDragEnd({ active, over }) {
    if (!canEdit || !over || active.id === over.id || savingOrder.current) return;
    const previous = sortedAgents.map((a) => a.id);
    const from = previous.indexOf(active.id);
    const to = previous.indexOf(over.id);
    if (from < 0 || to < 0) return;
    const next = arrayMove(previous, from, to);
    setActionError(null);
    setLocalOrder(next);
    savingOrder.current = true;
    try {
      await saveAgentOrder(next);
      reloadAgents();
    } catch (e) {
      setLocalOrder(previous);
      setActionError(e.message);
    } finally {
      savingOrder.current = false;
    }
  }

  const loadMetrics = useCallback(() => {
    listAgentMetrics()
      .then(setMetrics)
      .catch(() => {});
  }, []);

  useEffect(() => {
    loadMetrics();
    const timer = setInterval(loadMetrics, POLL_INTERVAL_MS);
    return () => clearInterval(timer);
  }, [loadMetrics]);

  const refresh = () => {
    reloadAgents();
    loadMetrics();
  };

  async function handleDelete(agent) {
    setBusy(true);
    setActionError(null);
    try {
      await deleteAgent(agent.id);
      setConfirmId(null);
      refresh();
    } catch (e) {
      setActionError(e.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <section data-testid="agents-page" className="space-y-3 rounded-lg bg-white p-4 shadow dark:bg-slate-800">
      <div className="flex items-center justify-between gap-2">
        <h2 className="text-lg font-semibold">Agents</h2>
        {canEdit && (
          <button
            type="button"
            data-testid="agent-add"
            onClick={() => setEditor({ agent: null })}
            className="rounded border px-2 py-0.5 text-sm"
          >
            Add agent
          </button>
        )}
      </div>
      {!agents && !error && (
        <p role="status" className="text-slate-500 dark:text-slate-400">
          Loading...
        </p>
      )}
      {error && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          Unable to load agents: {error}
        </p>
      )}
      {actionError && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          {actionError}
        </p>
      )}
      {agents && (
        <DndContext sensors={sensors} collisionDetection={closestCenter} onDragEnd={handleDragEnd}>
          <SortableContext items={sortedAgents.map((a) => a.id)} strategy={verticalListSortingStrategy}>
            <ul className="flex flex-col gap-3">
              {sortedAgents.map((agent) => (
                <AgentRow
                  key={agent.id}
                  agent={agent}
                  metrics={metrics[agent.id]}
                  nowMs={nowMs}
                  canEdit={canEdit}
                  busy={busy}
                  confirming={confirmId === agent.id}
                  onEdit={(a) => setEditor({ agent: a })}
                  onAskDelete={(a) => {
                    setActionError(null);
                    setConfirmId(a.id);
                  }}
                  onCancelDelete={() => setConfirmId(null)}
                  onDelete={handleDelete}
                />
              ))}
              {agents.length === 0 && <li className="text-sm text-slate-500 dark:text-slate-400">No agents</li>}
            </ul>
          </SortableContext>
        </DndContext>
      )}
      <AgentEditorDialog
        open={Boolean(editor)}
        agent={editor?.agent ?? null}
        onCancel={() => setEditor(null)}
        onSave={() => {
          setEditor(null);
          refresh();
        }}
        onDeleted={() => {
          setEditor(null);
          refresh();
        }}
      />
    </section>
  );
}
