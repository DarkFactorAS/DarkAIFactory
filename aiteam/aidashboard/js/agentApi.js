import { request } from "./TaskEditor.jsx";
import { apiFetch } from "./auth.jsx";

// Polling interval of the aiAgent (PollIntervalSeconds default 30).
export const POLL_INTERVAL_MS = 30000;
export const STALE_AFTER_POLLS = 3;
export const CAPABILITIES = ["ScrumMaster", "Planning", "Builder", "Review", "Merge", "Jira"];
export const PROVIDERS = ["Claude", "Copilot"];
export const CONTAINERS = ["aiagent-1", "aiagent-2", "aiagent-3"];

// Orders agents by sort_order ascending (null/undefined last). Ties are broken by
// name, then id (stable across polls). Both agent pages share this comparator.
function orderValue(agent) {
  const value = agent?.sort_order ?? agent?.sortOrder;
  return value === null || value === undefined || Number.isNaN(Number(value)) ? Infinity : Number(value);
}

export function compareAgents(a, b) {
  const oa = orderValue(a);
  const ob = orderValue(b);
  return (
    (oa === ob ? 0 : oa < ob ? -1 : 1) ||
    String(a?.name ?? "").localeCompare(String(b?.name ?? "")) ||
    (a?.id > b?.id ? 1 : a?.id < b?.id ? -1 : 0)
  );
}

// Persists the agent display order; ids is the full list of agent ids in order.
export async function saveAgentOrder(ids) {
  const response = await apiFetch("/api/agents/order", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ ids }),
  });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
}

// Returns { agents, nowMs }; nowMs comes from the server Date header (browser clock as fallback).
export async function listAgents() {
  const response = await apiFetch("/api/agents");
  if (!response.ok) throw new Error(`Request failed (${response.status})`);
  const agents = await response.json();
  const header = Date.parse(response.headers.get("Date") ?? "");
  return { agents, nowMs: Number.isNaN(header) ? Date.now() : header };
}
// Returns a map of agentId -> { allTime, last7Days }.
export async function listAgentMetrics() {
  const rows = await request("/api/agents/metrics");
  return Object.fromEntries(rows.map((m) => [m.agentId, m]));
}
export const listProjects = () => request("/api/agents/projects");

// Models for the model dropdown, from llm_models: [{ llmProvider, name, model, isDefault }].
// Only active models are listed; pass agentId when editing so the agent's current model is included too.
export const listModels = (agentId) =>
  request(agentId ? `/api/agents/models?agentId=${encodeURIComponent(agentId)}` : "/api/agents/models");

export const createAgent = (agent) =>
  request("/api/agents", { method: "POST", body: JSON.stringify(agent) });

export const updateAgent = (id, agent) =>
  request(`/api/agents/${id}`, { method: "PUT", body: JSON.stringify(agent) });

export const setAgentEnabled = (id, enabled) =>
  request(`/api/agents/${id}/enabled`, {
    method: "PATCH",
    body: JSON.stringify({ enabled }),
  });

export async function deleteAgent(id) {
  const response = await apiFetch(`/api/agents/${id}`, { method: "DELETE" });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
}

// heartbeatAt is stored as UTC; add 'Z' when the string carries no offset.
export function parseHeartbeat(heartbeatAt) {
  if (!heartbeatAt) return NaN;
  const text = /([zZ]|[+-]\d{2}:?\d{2})$/.test(heartbeatAt) ? heartbeatAt : heartbeatAt + "Z";
  return Date.parse(text);
}

export function isStale(heartbeatAt, nowMs, pollMs = POLL_INTERVAL_MS) {
  const time = parseHeartbeat(heartbeatAt);
  return Number.isNaN(time) || nowMs - time > STALE_AFTER_POLLS * pollMs;
}

export function statusLabel(agent, nowMs, pollMs = POLL_INTERVAL_MS) {
  if (!agent.enabled) return "Disabled";
  const status = agent.status;
  if (!status || isStale(status.heartbeatAt, nowMs, pollMs)) return "Offline";
  if (status.state === "Running") {
    return status.currentIssueKey || "Running";
  }
  if (status.state === "Idle") return null;
  return status.state;
}

// True when the card is working (shows the Jira key or "Running"): enabled, fresh heartbeat, state Running.
export function isWorking(agent, nowMs, pollMs = POLL_INTERVAL_MS) {
  const status = agent.status;
  if (!agent.enabled || !status || isStale(status.heartbeatAt, nowMs, pollMs)) return false;
  return status.state === "Running";
}

export function activeCapability(agent, nowMs, pollMs = POLL_INTERVAL_MS) {
  if (!isWorking(agent, nowMs, pollMs) || !agent.status.currentCapability) return null;
  const status = agent.status;
  const wanted = String(status.currentCapability).toLowerCase();
  return CAPABILITIES.find((c) => c.toLowerCase() === wanted) ?? null;
}

const WORK_CAPABILITIES = ["planning", "builder", "review"];

// Lower-cased issue keys an agent is actively planning, building or reviewing.
// An empty capability still counts as working; Jira-capability work does not.
export function workingIssueKeys(agents, nowMs, pollMs = POLL_INTERVAL_MS) {
  const keys = new Set();
  for (const agent of agents ?? []) {
    if (!isWorking(agent, nowMs, pollMs)) continue;
    const { currentIssueKey, currentCapability } = agent.status;
    if (!currentIssueKey) continue;
    if (currentCapability && !WORK_CAPABILITIES.includes(String(currentCapability).toLowerCase())) continue;
    keys.add(String(currentIssueKey).toLowerCase());
  }
  return keys;
}

// Map from lower-cased issue key to the sorted, de-duplicated capabilities (raw casing kept) of the
// agents working on it. Same filters and key normalisation as workingIssueKeys, but an agent
// without a capability is skipped because it has none to list.
export function workingCapabilitiesByKey(agents, nowMs, pollMs = POLL_INTERVAL_MS) {
  const byKey = new Map();
  for (const agent of agents ?? []) {
    if (!isWorking(agent, nowMs, pollMs)) continue;
    const { currentIssueKey, currentCapability } = agent.status;
    if (!currentIssueKey || !currentCapability) continue;
    if (!WORK_CAPABILITIES.includes(String(currentCapability).toLowerCase())) continue;
    const key = String(currentIssueKey).toLowerCase();
    const list = byKey.get(key) ?? [];
    const normalized = String(currentCapability).toLowerCase();
    if (!list.some((c) => String(c).toLowerCase() === normalized)) list.push(currentCapability);
    byKey.set(key, list);
  }
  for (const list of byKey.values()) list.sort();
  return byKey;
}

// ---- DFAI-268: error icons ----

// The last error of an agent that is enabled and online, otherwise null. The server already drops errors older than 24 h.
export function agentLastError(agent, nowMs, pollMs = POLL_INTERVAL_MS) {
  const status = agent?.status;
  if (!agent?.enabled || !status?.lastError || isStale(status.heartbeatAt, nowMs, pollMs)) return null;
  return status.lastError;
}

// Tooltip lines (plain text) for one error: time, capability, issue and the cleaned message.
export function errorLines(error, agentName) {
  const time = error?.at ? new Date(error.at) : null;
  const when = time && !Number.isNaN(time.getTime()) ? time.toLocaleString() : null;
  return [
    agentName ? `Agent: ${agentName}` : null,
    when ? `Time: ${when}` : null,
    error?.capability ? `Capability: ${error.capability}` : null,
    error?.issueKey ? `Issue: ${error.issueKey}` : null,
    error?.message ? `Message: ${error.message}` : null,
  ];
}

// Agents of one provider that currently show an error.
export function agentsWithError(agents, nowMs, matches = () => true, pollMs = POLL_INTERVAL_MS) {
  return (agents ?? []).filter((a) => matches(a) && agentLastError(a, nowMs, pollMs));
}

// Agents whose last error belongs to the given issue key (case-insensitive).
export function agentsWithErrorForIssue(agents, issueKey, nowMs, pollMs = POLL_INTERVAL_MS) {
  const wanted = String(issueKey ?? "").toLowerCase();
  if (!wanted) return [];
  return agentsWithError(
    agents,
    nowMs,
    (a) => String(a.status?.lastError?.issueKey ?? "").toLowerCase() === wanted,
    pollMs,
  );
}

export const getAiLabels = () => request("/api/settings/ai-labels");

export const getActiveStatuses = () => request("/api/settings/active-statuses");

export const saveActiveStatuses = (statuses) =>
  request("/api/settings/active-statuses", {
    method: "PUT",
    body: JSON.stringify({ statuses }),
  });

export const getStatusOrder = () => request("/api/settings/status-order");

export const saveStatusOrder = (statuses) =>
  request("/api/settings/status-order", {
    method: "PUT",
    body: JSON.stringify({ statuses }),
  });

export const getCardLabels = () => request("/api/settings/card-labels");

export const saveCardLabels = (labels) =>
  request("/api/settings/card-labels", { method: "PUT", body: JSON.stringify({ labels }) });

export const saveAiLabels = (labels) =>
  request("/api/settings/ai-labels", { method: "PUT", body: JSON.stringify({ labels }) });

// Tasks of the same project that are running now (DFAI-806); { running: [{ key, title, stepName }] }.
export const getApprovalConflicts = (key) => request(`/api/tasks/${encodeURIComponent(key)}/approval-conflicts`);

// mode is 'queue' (start after the running tasks are done) or 'run' (start now).
export const approveTask = (key, mode = "run") =>
  request(`/api/tasks/${encodeURIComponent(key)}/approve`, { method: "POST", body: JSON.stringify({ mode }) });

export const approvePlan = (key, mode = "run") =>
  request(`/api/tasks/${encodeURIComponent(key)}/approve-plan`, { method: "POST", body: JSON.stringify({ mode }) });

export const mergeTask = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/merge`, { method: "POST" });

export const startTask = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/start`, { method: "POST" });

export const startTaskAnyway = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/start-anyway`, { method: "POST" });

export const retryTask = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/retry`, { method: "POST" });

export const closeTask = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/close`, { method: "POST" });
export const wontFixTask = (key) =>
  request(`/api/tasks/${encodeURIComponent(key)}/wontfix`, { method: "POST" });

// The whole conversation of a task (oldest first).
export const getTaskConversation = (key) => request(`/api/tasks/${encodeURIComponent(key)}/conversation`);

export const getTeamName = () => request("/api/settings/team-name");

export const saveTeamName = (teamName) =>
  request("/api/settings/team-name", { method: "PUT", body: JSON.stringify({ teamName }) });

export const getWaitingAlertMinutes = () => request("/api/settings/waiting-alert-minutes");

export const saveWaitingAlertMinutes = (waitingAlertMinutes) =>
  request("/api/settings/waiting-alert-minutes", { method: "PUT", body: JSON.stringify({ waitingAlertMinutes }) });

export const getCopilotReviewTimeoutMinutes = () => request("/api/settings/copilot-review-timeout-minutes");

export const saveCopilotReviewTimeoutMinutes = (copilotReviewTimeoutMinutes) =>
  request("/api/settings/copilot-review-timeout-minutes", { method: "PUT", body: JSON.stringify({ copilotReviewTimeoutMinutes }) });

export const getStuckTaskMinutes = () => request("/api/settings/stuck-task-minutes");

export const saveStuckTaskMinutes = (stuckTaskMinutes) =>
  request("/api/settings/stuck-task-minutes", { method: "PUT", body: JSON.stringify({ stuckTaskMinutes }) });

export const getSpeechLanguage = () => request("/api/settings/speech-language");

export const saveSpeechLanguage = (speechLanguage) =>
  request("/api/settings/speech-language", { method: "PUT", body: JSON.stringify({ speechLanguage }) });

export const PROJECTS_CHANGED_EVENT = "aidashboard:projects-changed";

export const getProjects = () => request("/api/settings/projects");

export const createProject = (projectKey, jiraProjectKey, targetRepositoryUrl, autoMerge = false, websiteUrl = "", reviewEnabled = true, subTaskReviewEnabled = false) =>
  request("/api/settings/projects", {
    method: "POST",
    body: JSON.stringify({ projectKey, jiraProjectKey: jiraProjectKey || null, targetRepositoryUrl, autoMerge, websiteUrl: websiteUrl || null, reviewEnabled, subTaskReviewEnabled }),
  });

export const updateProject = (id, projectKey, jiraProjectKey, targetRepositoryUrl, autoMerge = false, websiteUrl = "", reviewEnabled = true, subTaskReviewEnabled = false) =>
  request(`/api/settings/projects/${id}`, {
    method: "PUT",
    body: JSON.stringify({ projectKey, jiraProjectKey: jiraProjectKey || null, targetRepositoryUrl, autoMerge, websiteUrl: websiteUrl || null, reviewEnabled, subTaskReviewEnabled }),
  });

// DELETE answers 204 (no body), which the shared request() helper cannot parse.
export async function deleteProject(id) {
  const response = await apiFetch(`/api/settings/projects/${id}`, { method: "DELETE" });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
}

export const TASK_TEMPLATES_CHANGED_EVENT = "aidashboard:task-templates-changed";

export const getTaskTemplates = () => request("/api/task-templates");

export const createTaskTemplate = (name, description, mode) =>
  request("/api/task-templates", { method: "POST", body: JSON.stringify({ name, description, mode }) });

export const updateTaskTemplate = (id, name, description, mode) =>
  request(`/api/task-templates/${id}`, { method: "PUT", body: JSON.stringify({ name, description, mode }) });

// DELETE answers 204 (no body), which the shared request() helper cannot parse.
export async function deleteTaskTemplate(id) {
  const response = await apiFetch(`/api/task-templates/${id}`, { method: "DELETE" });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
}

// aiAgent prompt rules per ruleset (capability_rules). Listing is public; writes need a session.
export const getCapabilityRules = () => request("/api/settings/rules");

export const setRulesetEnabled = (name, enabled) =>
  request(`/api/settings/rulesets/${encodeURIComponent(name)}`, {
    method: "PUT",
    body: JSON.stringify({ enabled }),
  });

export const createCapabilityRule = (ruleset, rule) =>
  request(`/api/settings/rulesets/${encodeURIComponent(ruleset)}/rules`, {
    method: "POST",
    body: JSON.stringify(rule),
  });

export const updateCapabilityRule = (id, rule) =>
  request(`/api/settings/rules/${id}`, { method: "PUT", body: JSON.stringify(rule) });

// DELETE answers 204 (no body), which the shared request() helper cannot parse.
export async function deleteCapabilityRule(id) {
  const response = await apiFetch(`/api/settings/rules/${id}`, { method: "DELETE" });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
}

// Saves a drag-and-drop order; the server renumbers the rules 10, 20, 30, ... and returns them.
export const reorderCapabilityRules = (ruleset, ruleIds) =>
  request(`/api/settings/rulesets/${encodeURIComponent(ruleset)}/order`, {
    method: "PUT",
    body: JSON.stringify({ ruleIds }),
  });

// Read-only rules that stay in aiagent's code, grouped like the editable rulesets.
export const getBuiltInRules = () => request("/api/settings/rules/built-in");

// One-click on/off for a single rule; changes only its enabled flag.
export const setCapabilityRuleEnabled = (id, enabled) =>
  request(`/api/settings/rules/${id}/enabled`, { method: "PUT", body: JSON.stringify({ enabled }) });

// Moves a task to any flow step (key or name).
export const moveTask = (key, step) =>
  request(`/api/tasks/${encodeURIComponent(key)}/move`, { method: "POST", body: JSON.stringify({ step }) });

// The flow (steps) and the flags of the task system.
export const listFlowSteps = () => request("/api/flow/steps");
export const saveFlowStep = (key, step) =>
  request(`/api/flow/steps/${encodeURIComponent(key)}`, { method: "PUT", body: JSON.stringify(step) });
export const deleteFlowStep = (key) =>
  request(`/api/flow/steps/${encodeURIComponent(key)}`, { method: "DELETE" });
export const listFlags = () => request("/api/flow/flags");
export const saveFlag = (key, flag) =>
  request(`/api/flow/flags/${encodeURIComponent(key)}`, { method: "PUT", body: JSON.stringify(flag) });
export const deleteFlag = (key) => request(`/api/flow/flags/${encodeURIComponent(key)}`, { method: "DELETE" });

// Jira board (only when Jira is configured): open Jira issues with their connected AI task.
export const listJiraIssues = () => request("/api/jira/issues");
export const importJiraIssue = (jiraKey) =>
  request(`/api/jira/issues/${encodeURIComponent(jiraKey)}/import`, { method: "POST" });
export const connectJiraIssue = (jiraKey, taskKey) =>
  request(`/api/jira/issues/${encodeURIComponent(jiraKey)}/connect`, {
    method: "POST",
    body: JSON.stringify({ taskKey }),
  });

// Link to a Jira issue; null without a base URL (Jira not configured) or key.
export function jiraIssueUrl(baseUrl, jiraKey) {
  if (!baseUrl || !jiraKey) return null;
  return `${String(baseUrl).replace(/\/+$/, "")}/browse/${encodeURIComponent(jiraKey)}`;
}
