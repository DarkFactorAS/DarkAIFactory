import { CAPABILITIES, activeCapability, compareAgents, isWorking, statusLabel, agentLastError, errorLines } from "./agentApi.js";

export const AGENT_VIEW_STORAGE_KEY = "aidashboard.agentView";
export const AGENT_VIEWS = ["full", "medium", "small", "none"];
export const DEFAULT_AGENT_VIEW = "small";

export function normalizeAgentView(value) {
  return AGENT_VIEWS.includes(value) ? value : DEFAULT_AGENT_VIEW;
}

export function readStoredAgentView() {
  try {
    return normalizeAgentView(window.localStorage.getItem(AGENT_VIEW_STORAGE_KEY));
  } catch {
    return DEFAULT_AGENT_VIEW;
  }
}

export function storeAgentView(value) {
  try {
    window.localStorage.setItem(AGENT_VIEW_STORAGE_KEY, normalizeAgentView(value));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}

// Which parts each view shows. The status badge is shown on every card.
export function agentViewFields(view) {
  const v = normalizeAgentView(view);
  const full = v === "full";
  const cards = full || v === "medium";
  return {
    cards,
    strip: v === "small",
    role: full,
    projects: full,
    errorIcon: full,
    modelLine: full,
    metrics: full,
  };
}

// One compact entry per agent for the small view, in the shared agent order.
export function agentStrip(agents, nowMs) {
  return [...(agents ?? [])]
    .filter(Boolean)
    .sort(compareAgents)
    .map((agent) => {
      const label = statusLabel(agent, nowMs);
      let state = "idle";
      if (!agent.enabled) state = "disabled";
      else if (isWorking(agent, nowMs)) state = "working";
      else if (label === "Offline") state = "offline";

      const lastError = agentLastError(agent, nowMs);
      const error = lastError != null;
      const statusText =
        state === "disabled" ? "Disabled" : state === "working" ? "Working" : state === "offline" ? "Offline" : label ?? "Idle";
      const lines = [`Status: ${statusText}`];
      if (state === "working" && agent.status?.currentIssueKey) lines.push(`Issue: ${agent.status.currentIssueKey}`);
      const names = (agent.capabilities ?? []).filter((c) => c?.enabled).map((c) => c.capability ?? c.name);
      lines.push(`Capabilities: ${names.length ? names.join(", ") : "none"}`);
      if (error) lines.push(...errorLines(lastError).filter((line) => line != null));
      return { key: agent.id ?? agent.name, name: agent.name, state, error, tooltip: lines.join("\n") };
    });
}

// Compatibility exports for the capability strip: one entry per enabled capability, with the number of
// enabled agents offering it and whether an agent is currently working with it.
export function capabilityStrip(agents, nowMs) {
  const byCapability = new Map();
  for (const agent of agents ?? []) {
    if (!agent?.enabled) continue;
    const active = activeCapability(agent, nowMs);
    for (const c of agent.capabilities ?? []) {
      if (!c?.enabled) continue;
      const name = c.capability ?? c.name;
      const entry = byCapability.get(name) ?? { capability: name, count: 0, active: false, agents: [] };
      entry.count += 1;
      entry.agents.push(agent.name);
      if (active === name) entry.active = true;
      byCapability.set(name, entry);
    }
  }
  const rank = (name) => {
    const i = CAPABILITIES.indexOf(name);
    return i < 0 ? CAPABILITIES.length : i;
  };
  return [...byCapability.values()].sort((a, b) => rank(a.capability) - rank(b.capability) || a.capability.localeCompare(b.capability));
}

export function capabilityTooltip(entry) {
  return `${entry.capability}: ${entry.count} agent${entry.count === 1 ? "" : "s"}${entry.agents?.length ? ` (${entry.agents.join(", ")})` : ""}`;
}

// Names of enabled agents that are offline, and agents (with their error) that currently show an error.
export function stripProblems(agents, nowMs) {
  const offline = [];
  const errors = [];
  for (const agent of agents ?? []) {
    if (!agent) continue;
    if (agent.enabled && statusLabel(agent, nowMs) === "Offline") offline.push(agent.name);
    const error = agentLastError(agent, nowMs);
    if (error) errors.push({ agent: agent.name, error });
  }
  return { offline, errors };
}
