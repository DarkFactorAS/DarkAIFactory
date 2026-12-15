import { CAPABILITIES, activeCapability, statusLabel, agentLastError } from "./agentApi.js";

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
    role: cards,
    projects: cards,
    errorIcon: cards,
    modelLine: full,
    metrics: full,
  };
}

const byName = (a, b) => String(a.agent ?? a).localeCompare(String(b.agent ?? b));

// One entry per capability that at least one enabled agent has (or is running right now).
export function capabilityStrip(agents, nowMs) {
  const entries = new Map(); // lower-cased capability -> { capability, workers }
  for (const agent of agents ?? []) {
    if (!agent || agent.enabled === false) continue;
    const active = activeCapability(agent, nowMs);
    const names = (agent.capabilities ?? []).filter((c) => c?.enabled).map((c) => c.capability ?? c.name);
    if (active) names.push(active);
    const seen = new Set();
    for (const name of names) {
      if (name == null) continue;
      const lower = String(name).toLowerCase();
      if (seen.has(lower)) continue;
      seen.add(lower);
      let entry = entries.get(lower);
      if (!entry) {
        entry = { capability: CAPABILITIES.find((c) => c.toLowerCase() === lower) ?? String(name), workers: [] };
        entries.set(lower, entry);
      }
      const isActive = active != null && active.toLowerCase() === lower;
      entry.workers.push({
        agent: agent.name,
        issueKey: isActive ? agent.status?.currentIssueKey || null : null,
        active: isActive,
      });
    }
  }
  const rank = (c) => {
    const i = CAPABILITIES.indexOf(c);
    return i < 0 ? CAPABILITIES.length : i;
  };
  return [...entries.values()]
    .map(({ capability, workers }) => {
      workers.sort(byName);
      return { capability, count: workers.length, active: workers.some((w) => w.active), workers };
    })
    .sort((a, b) => rank(a.capability) - rank(b.capability) || a.capability.toLowerCase().localeCompare(b.capability.toLowerCase()));
}

export function capabilityTooltip(entry) {
  return (entry?.workers ?? [])
    .map((w) => (w.active ? `${w.agent}: ${w.issueKey || "running"}` : w.agent))
    .join("\n");
}

// Offline agents and fresh errors, each sorted by agent name.
export function stripProblems(agents, nowMs) {
  const offline = [];
  const errors = [];
  for (const agent of agents ?? []) {
    if (!agent) continue;
    if (statusLabel(agent, nowMs) === "Offline") offline.push(agent.name);
    const error = agentLastError(agent, nowMs);
    if (error != null) errors.push({ agent: agent.name, error });
  }
  offline.sort((a, b) => String(a).localeCompare(String(b)));
  errors.sort(byName);
  return { offline, errors };
}
