// Canonical order (mirrors CAPABILITIES in agentApi.js, which cannot be imported in plain node tests).
const CAPABILITIES = ["ScrumMaster", "Planning", "Builder", "Review", "Merge", "Jira"];

// Enabled capability names of an agent, in the canonical CAPABILITIES order (unknown ones last).
export function enabledCapabilities(agent) {
  const names = (agent?.capabilities ?? []).filter((c) => c.enabled).map((c) => c.capability);
  const rank = (n) => {
    const i = CAPABILITIES.indexOf(n);
    return i === -1 ? CAPABILITIES.length : i;
  };
  return [...names].sort((a, b) => rank(a) - rank(b));
}

// Status badge text for the agents page: the dashboard label, or "Idle" for a healthy idle agent.
export function pageStatusText(label) {
  return label ?? "Idle";
}

// Metrics ranges shown side by side (no toggle).
export const METRIC_RANGES = [
  ["allTime", "All time"],
  ["last7Days", "Last 7 days"],
];
