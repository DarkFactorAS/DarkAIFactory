export const AUTO_HIDE_AGENTS_STORAGE_KEY = "aidashboard.autoHideAgents";

export function readStoredAutoHide() {
  try {
    return window.localStorage.getItem(AUTO_HIDE_AGENTS_STORAGE_KEY) === "true";
  } catch {
    return false;
  }
}

export function storeAutoHide(value) {
  try {
    window.localStorage.setItem(AUTO_HIDE_AGENTS_STORAGE_KEY, String(value));
  } catch {
    // Storage may be blocked; the choice then only lasts for this page view.
  }
}

// An agent is active when it is working (Running) or reports an error. Idle, Offline and Disabled are not.
// The status helpers from agentApi.js are injected so this stays free of React/JSX imports.
export function isActiveAgent(agent, nowMs, { isWorking, agentLastError }) {
  return !!isWorking(agent, nowMs) || !!agentLastError(agent, nowMs);
}

export function shouldShowAgent(agent, autoHide, nowMs, helpers) {
  return !autoHide || isActiveAgent(agent, nowMs, helpers);
}
