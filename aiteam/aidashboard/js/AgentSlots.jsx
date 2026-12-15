import { useCallback, useEffect, useState } from "react";
import AgentMetrics from "./AgentMetrics.jsx";
import ErrorIcon from "./ErrorIcon.jsx";
import { AGENT_VIEWS, agentViewFields, capabilityStrip, capabilityTooltip, stripProblems } from "./agentView.js";
import useAgentView from "./useAgentView.js";
import { POLL_INTERVAL_MS, activeCapability, agentLastError, errorLines, compareAgents, isWorking, listAgentMetrics, statusLabel } from "./agentApi.js";

const ACTIVE_HIGHLIGHT = "bg-blue-600 text-white font-semibold ring-2 ring-blue-300";

function statusBadgeColors(label, highlightKey) {
  if (highlightKey) return ACTIVE_HIGHLIGHT;
  if (label === "Disabled") return "bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200";
  if (label === "Offline") return "bg-red-100 text-red-800 dark:bg-red-900 dark:text-red-200";
  return "bg-slate-100 dark:bg-slate-700";
}

const VIEW_LABELS = { full: "Full", medium: "Medium", small: "Small", none: "None" };

function AgentViewSelector({ view, onChange }) {
  return (
    <div
      data-testid="agent-view-selector"
      role="group"
      aria-label="Agent card view"
      className="inline-flex shrink-0 overflow-hidden rounded border border-slate-300 text-xs dark:border-slate-600"
    >
      {AGENT_VIEWS.map((key) => (
        <button key={key} type="button" aria-pressed={view === key} onClick={() => onChange(key)} className={"px-2 py-0.5 " + (view === key ? "bg-blue-600 text-white" : "")}>
          {VIEW_LABELS[key]}
        </button>
      ))}
    </div>
  );
}

function AgentCard({ agent, metrics, view, nowMs }) {
  const show = agentViewFields(view);
  const label = statusLabel(agent, nowMs);
  const active = activeCapability(agent, nowMs);
  const working = isWorking(agent, nowMs);
  const issueKey = agent.status?.currentIssueKey;
  const highlightKey = working && !!issueKey && label === issueKey;
  const lastError = agentLastError(agent, nowMs);
  const chips = agent.capabilities.filter((c) => c.enabled).map((c) => c.capability);
  if (active && !chips.some((c) => c.toLowerCase() === active.toLowerCase())) chips.push(active);

  return (
    <li
      data-testid="agent-card"
      data-working={working ? "true" : "false"}
      className={
        "rounded border-2 p-3 text-sm " +
        (working ? "border-blue-600 ring-2 ring-blue-300" : "border-slate-200 dark:border-slate-700")
      }
    >
      <div className="flex items-start justify-between gap-2">
        <span className="flex items-center gap-1 font-semibold">
          {agent.name}
          {show.errorIcon && lastError && <ErrorIcon label={`${agent.name} error`} lines={errorLines(lastError)} className="font-normal" />}
        </span>
          <div className="flex flex-wrap items-center justify-end gap-1">
            {chips.map((c) =>
              active && c.toLowerCase() === active.toLowerCase() ? (
                <span
                  key={c}
                  aria-current="step"
                  data-testid="agent-active-capability"
                  title="Currently running"
                  className={"rounded px-2 py-0.5 text-xs " + ACTIVE_HIGHLIGHT}
                >
                  {c}
                  <span className="sr-only"> (active)</span>
                </span>
              ) : (
                <span key={c} className="rounded bg-blue-100 dark:bg-blue-900 px-2 py-0.5 text-xs">
                  {c}
                </span>
              ),
            )}
            {label && (
              <span
                className={"rounded px-2 py-0.5 text-xs " + statusBadgeColors(label, highlightKey)}
                data-testid="agent-status"
                {...(highlightKey ? { "aria-current": "step", title: "Currently working on" } : {})}
              >
                {label}
                {highlightKey && <span className="sr-only"> (active)</span>}
              </span>
            )}
          </div>
      </div>
      {show.role && <p className="text-slate-600 dark:text-slate-300">{agent.role}</p>}
      {show.modelLine && (
        <p className="text-xs text-slate-500 dark:text-slate-400">
          {agent.llmProvider} / {agent.llmModel || "default"}
          {agent.container ? ` / ${agent.container}` : ""}
        </p>
      )}
      {show.projects && (
        <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">Projects: {agent.projects.join(", ") || "none"}</p>
      )}
      {show.metrics && <AgentMetrics metrics={metrics} range="allTime" />}
    </li>
  );
}

function AgentCapabilityStrip({ agents, nowMs }) {
  const entries = capabilityStrip(agents, nowMs);
  const { offline, errors } = stripProblems(agents, nowMs);
  const errorLinesAll = errors.flatMap((e, i) => (i === 0 ? [] : [null]).concat(errorLines(e.error, e.agent)));
  return (
    <div data-testid="agent-capability-strip" className="flex flex-wrap items-center gap-1">
      {entries.length === 0 && <span className="text-xs text-slate-500 dark:text-slate-400">No capabilities</span>}
      {entries.map((entry) => {
        const text = entry.count > 1 ? `${entry.capability} ×${entry.count}` : entry.capability;
        return entry.active ? (
          <span
            key={entry.capability}
            data-testid="agent-strip-capability"
            title={capabilityTooltip(entry)}
            aria-current="true"
            data-active="true"
            className={"rounded px-2 py-0.5 text-xs " + ACTIVE_HIGHLIGHT}
          >
            {text}
            <span className="sr-only"> (active)</span>
          </span>
        ) : (
          <span
            key={entry.capability}
            data-testid="agent-strip-capability"
            title={capabilityTooltip(entry)}
            className="rounded bg-blue-100 dark:bg-blue-900 px-2 py-0.5 text-xs"
          >
            {text}
          </span>
        );
      })}
      {offline.length > 0 && (
        <span
          data-testid="agent-strip-offline"
          title={offline.join(", ")}
          className={"rounded px-2 py-0.5 text-xs " + statusBadgeColors("Offline", false)}
        >
          {offline.length} offline
        </span>
      )}
      {errors.length > 0 && (
        <span data-testid="agent-strip-error">
          <ErrorIcon label="Agent errors" lines={errorLinesAll} />
        </span>
      )}
    </div>
  );
}

// Agents are visible to everyone.
// The card detail level is a browser-only preference.
export default function AgentSlots({ agents, nowMs, error }) {
  const { agentView, setAgentView } = useAgentView();
  const [metrics, setMetrics] = useState({});
  const loadMetrics = useCallback(() => {
    listAgentMetrics()
      .then((nextMetrics) => setMetrics(nextMetrics))
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (agentView !== "full") return undefined;
    loadMetrics();
    const timer = setInterval(loadMetrics, POLL_INTERVAL_MS);
    return () => clearInterval(timer);
  }, [loadMetrics, agentView]);

  return (
    <section data-testid="agent-slots" className="space-y-3 rounded-lg bg-white dark:bg-slate-800 p-4 shadow">
      <h2 className="text-lg font-semibold">Agents</h2>
      <div className="flex justify-start">
        <AgentViewSelector view={agentView} onChange={setAgentView} />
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
      {agents && agentViewFields(agentView).strip && <AgentCapabilityStrip agents={agents} nowMs={nowMs} />}
      {agents && agentViewFields(agentView).cards && (
        <ul className="flex flex-col gap-3">
          {[...(agents ?? [])].sort(compareAgents).map((agent) => (
            <AgentCard key={agent.id} agent={agent} metrics={metrics[agent.id]} view={agentView} nowMs={nowMs} />
          ))}
        </ul>
      )}
    </section>
  );
}
