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
// An agent whose status label is Error/Failed is shown as an error even without a lastError; Disabled/Offline are not.
export function isActiveAgent(agent, nowMs, { isWorking, agentLastError, statusLabel }) {
  if (isWorking(agent, nowMs) || agentLastError(agent, nowMs)) return true;
  const label = statusLabel ? statusLabel(agent, nowMs) : null;
  return typeof label === "string" && /^(error|failed)$/i.test(label.trim());
}

export function shouldShowAgent(agent, autoHide, nowMs, helpers) {
  return !autoHide || isActiveAgent(agent, nowMs, helpers);
}
