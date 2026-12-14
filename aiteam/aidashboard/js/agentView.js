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

// Which card fields each view shows. The status badge is shown in every view.
export function agentViewFields(view) {
  const v = normalizeAgentView(view);
  const detailed = v === "full" || v === "medium";
  return {
    role: detailed,
    projects: detailed,
    errorIcon: detailed,
    modelLine: v === "full",
    metrics: v === "full",
  };
}
