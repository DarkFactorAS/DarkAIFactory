// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import * as api from "./agentApi.js";

let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn(async () => ({ ok: true, status: 200, json: async () => ({ ok: true }), headers: { get: () => null } }));
  vi.stubGlobal("fetch", fetchMock);
});
afterEach(() => vi.unstubAllGlobals());

const NOW = Date.parse("2026-01-01T12:00:00Z");
const fresh = new Date(NOW).toISOString();

const calls = [
  [() => api.listProjects(), "GET", "/api/agents/projects"],
  [() => api.listModels(), "GET", "/api/agents/models"],
  [() => api.listModels(5), "GET", "/api/agents/models?agentId=5"],
  [() => api.createAgent({ name: "a" }), "POST", "/api/agents"],
  [() => api.updateAgent(3, { name: "a" }), "PUT", "/api/agents/3"],
  [() => api.setAgentEnabled(3, true), "PATCH", "/api/agents/3/enabled"],
  [() => api.getAiLabels(), "GET", "/api/settings/ai-labels"],
  [() => api.getActiveStatuses(), "GET", "/api/settings/active-statuses"],
  [() => api.saveActiveStatuses(["a"]), "PUT", "/api/settings/active-statuses"],
  [() => api.getStatusOrder(), "GET", "/api/settings/status-order"],
  [() => api.saveStatusOrder(["a"]), "PUT", "/api/settings/status-order"],
  [() => api.getCardLabels(), "GET", "/api/settings/card-labels"],
  [() => api.saveCardLabels(["a"]), "PUT", "/api/settings/card-labels"],
  [() => api.saveAiLabels(["a"]), "PUT", "/api/settings/ai-labels"],
  [() => api.approveTask("A-1"), "POST", "/api/tasks/A-1/approve"],
  [() => api.approveTask("A-1", "queue"), "POST", "/api/tasks/A-1/approve"],
  [() => api.approvePlan("A-1", "run"), "POST", "/api/tasks/A-1/approve-plan"],
  [() => api.getApprovalConflicts("A-1"), "GET", "/api/tasks/A-1/approval-conflicts"],
  [() => api.mergeTask("A-1"), "POST", "/api/tasks/A-1/merge"],
  [() => api.startTask("A-1"), "POST", "/api/tasks/A-1/start"],
  [() => api.startTaskAnyway("A-1"), "POST", "/api/tasks/A-1/start-anyway"],
  [() => api.retryTask("A-1"), "POST", "/api/tasks/A-1/retry"],
  [() => api.closeTask("A-1"), "POST", "/api/tasks/A-1/close"],
  [() => api.wontFixTask("A-1"), "POST", "/api/tasks/A-1/wontfix"],
  [() => api.getTaskConversation("A-1"), "GET", "/api/tasks/A-1/conversation"],
  [() => api.getTeamName(), "GET", "/api/settings/team-name"],
  [() => api.saveTeamName("T"), "PUT", "/api/settings/team-name"],
  [() => api.getWaitingAlertMinutes(), "GET", "/api/settings/waiting-alert-minutes"],
  [() => api.saveWaitingAlertMinutes(5), "PUT", "/api/settings/waiting-alert-minutes"],
  [() => api.getCopilotReviewTimeoutMinutes(), "GET", "/api/settings/copilot-review-timeout-minutes"],
  [() => api.saveCopilotReviewTimeoutMinutes(0), "PUT", "/api/settings/copilot-review-timeout-minutes"],
  [() => api.getStuckTaskMinutes(), "GET", "/api/settings/stuck-task-minutes"],
  [() => api.saveStuckTaskMinutes(5), "PUT", "/api/settings/stuck-task-minutes"],
  [() => api.getSpeechLanguage(), "GET", "/api/settings/speech-language"],
  [() => api.saveSpeechLanguage("en-US"), "PUT", "/api/settings/speech-language"],
  [() => api.getProjects(), "GET", "/api/settings/projects"],
  [() => api.createProject("A", "", "url"), "POST", "/api/settings/projects"],
  [() => api.updateProject(2, "A", "J", "url", true), "PUT", "/api/settings/projects/2"],
  [() => api.getTaskTemplates(), "GET", "/api/task-templates"],
  [() => api.createTaskTemplate("n", "d", "m"), "POST", "/api/task-templates"],
  [() => api.updateTaskTemplate(2, "n", "d", "m"), "PUT", "/api/task-templates/2"],
  [() => api.getCapabilityRules(), "GET", "/api/settings/rules"],
  [() => api.setRulesetEnabled("a b", true), "PUT", "/api/settings/rulesets/a%20b"],
  [() => api.createCapabilityRule("rs", {}), "POST", "/api/settings/rulesets/rs/rules"],
  [() => api.updateCapabilityRule(4, {}), "PUT", "/api/settings/rules/4"],
  [() => api.reorderCapabilityRules("rs", [1, 2]), "PUT", "/api/settings/rulesets/rs/order"],
  [() => api.getBuiltInRules(), "GET", "/api/settings/rules/built-in"],
  [() => api.setCapabilityRuleEnabled(4, false), "PUT", "/api/settings/rules/4/enabled"],
  [() => api.moveTask("A-1", "Done"), "POST", "/api/tasks/A-1/move"],
  [() => api.listFlowSteps(), "GET", "/api/flow/steps"],
  [() => api.saveFlowStep("S", {}), "PUT", "/api/flow/steps/S"],
  [() => api.deleteFlowStep("S"), "DELETE", "/api/flow/steps/S"],
  [() => api.listFlags(), "GET", "/api/flow/flags"],
  [() => api.saveFlag("F", {}), "PUT", "/api/flow/flags/F"],
  [() => api.deleteFlag("F"), "DELETE", "/api/flow/flags/F"],
  [() => api.listJiraIssues(), "GET", "/api/jira/issues"],
  [() => api.importJiraIssue("J-1"), "POST", "/api/jira/issues/J-1/import"],
  [() => api.connectJiraIssue("J-1", "A-1"), "POST", "/api/jira/issues/J-1/connect"],
  [() => api.deleteProject(2), "DELETE", "/api/settings/projects/2"],
  [() => api.deleteTaskTemplate(2), "DELETE", "/api/task-templates/2"],
  [() => api.deleteCapabilityRule(2), "DELETE", "/api/settings/rules/2"],
  [() => api.deleteAgent(2), "DELETE", "/api/agents/2"],
  [() => api.saveAgentOrder([1, 2]), "PUT", "/api/agents/order"],
];

test.each(calls)("request %#", async (call, method, url) => {
  await call();
  const [calledUrl, options] = fetchMock.mock.calls.at(-1);
  expect(calledUrl).toBe(url);
  expect(options.method ?? "GET").toBe(method);
});

test.each([
  [() => api.deleteProject(2)],
  [() => api.deleteTaskTemplate(2)],
  [() => api.deleteCapabilityRule(2)],
  [() => api.deleteAgent(2)],
  [() => api.saveAgentOrder([1])],
])("failing writes surface server message or generic text %#", async (call) => {
  fetchMock.mockResolvedValueOnce({ ok: false, status: 409, json: async () => ({ error: "conflict" }) });
  await expect(call()).rejects.toMatchObject({ message: "conflict", status: 409 });
  fetchMock.mockResolvedValueOnce({ ok: false, status: 500, json: async () => { throw new Error("no body"); } });
  await expect(call()).rejects.toMatchObject({ message: "Request failed (500)" });
});

test("createProject and updateProject send websiteUrl or null", async () => {
  await api.createProject("A", "", "https://x/r.git", false, "https://example.com");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).websiteUrl).toBe("https://example.com");
  await api.updateProject(2, "A", "", "https://x/r.git", false, "");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).websiteUrl).toBeNull();
  await api.createProject("A", "", "https://x/r.git");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).websiteUrl).toBeNull();
});

test("createProject and updateProject send reviewEnabled (default true)", async () => {
  await api.createProject("A", "", "https://x/r.git");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).reviewEnabled).toBe(true);
  await api.createProject("A", "", "https://x/r.git", false, "", false);
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).reviewEnabled).toBe(false);
  await api.updateProject(2, "A", "", "https://x/r.git");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).reviewEnabled).toBe(true);
  await api.updateProject(2, "A", "", "https://x/r.git", true, "", false);
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).reviewEnabled).toBe(false);
});

test("createProject and updateProject send subTaskReviewEnabled (default false)", async () => {
  await api.createProject("A", "", "https://x/r.git");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).subTaskReviewEnabled).toBe(false);
  await api.createProject("A", "", "https://x/r.git", false, "", true, true);
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).subTaskReviewEnabled).toBe(true);
  await api.updateProject(2, "A", "", "https://x/r.git");
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).subTaskReviewEnabled).toBe(false);
  await api.updateProject(2, "A", "", "https://x/r.git", false, "", true, true);
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body).subTaskReviewEnabled).toBe(true);
});

test("listAgents and listAgentMetrics", async () => {
  fetchMock.mockResolvedValueOnce({ ok: true, headers: { get: () => "Thu, 01 Jan 2026 12:00:00 GMT" }, json: async () => [{ id: 1 }] });
  expect(await api.listAgents()).toEqual({ agents: [{ id: 1 }], nowMs: NOW });
  fetchMock.mockResolvedValueOnce({ ok: true, headers: { get: () => null }, json: async () => [] });
  expect((await api.listAgents()).nowMs).toBeGreaterThan(0);
  fetchMock.mockResolvedValueOnce({ ok: false, status: 503 });
  await expect(api.listAgents()).rejects.toThrow("Request failed (503)");
  fetchMock.mockResolvedValueOnce({ ok: true, status: 200, json: async () => [{ agentId: 7, allTime: {} }] });
  expect(await api.listAgentMetrics()).toEqual({ 7: { agentId: 7, allTime: {} } });
});

test("compareAgents orders by sort order, name, id", () => {
  const list = [{ id: 3, name: "b" }, { id: 2, name: "a" }, { id: 1, name: "a", sortOrder: 5 }, { id: 4, name: "a", sort_order: "x" }, { id: 5, name: "a" }];
  expect(list.sort(api.compareAgents).map((a) => a.id)).toEqual([1, 2, 4, 5, 3]);
  expect(api.compareAgents({}, {})).toBe(0);
});

test("heartbeat, status and capability helpers", () => {
  expect(api.parseHeartbeat(null)).toBeNaN();
  expect(api.parseHeartbeat("2026-01-01T12:00:00")).toBe(NOW);
  expect(api.parseHeartbeat("2026-01-01T12:00:00+01:00")).toBe(NOW - 3600000);
  expect(api.isStale("bad", NOW)).toBe(true);
  expect(api.isStale(fresh, NOW)).toBe(false);
  expect(api.isStale(fresh, NOW + 100000)).toBe(true);
  const running = { enabled: true, status: { state: "Running", heartbeatAt: fresh, currentIssueKey: "A-1", currentCapability: "builder" } };
  expect(api.statusLabel({ enabled: false }, NOW)).toBe("Disabled");
  expect(api.statusLabel({ enabled: true }, NOW)).toBe("Offline");
  expect(api.statusLabel(running, NOW)).toBe("A-1");
  expect(api.statusLabel({ ...running, status: { ...running.status, currentIssueKey: null } }, NOW)).toBe("Running");
  expect(api.statusLabel({ ...running, status: { ...running.status, state: "Idle" } }, NOW)).toBeNull();
  expect(api.statusLabel({ ...running, status: { ...running.status, state: "Error" } }, NOW)).toBe("Error");
  expect(api.isWorking(running, NOW)).toBe(true);
  expect(api.isWorking({ enabled: true }, NOW)).toBe(false);
  expect(api.activeCapability(running, NOW)).toBe("Builder");
  expect(api.activeCapability({ ...running, status: { ...running.status, currentCapability: "zzz" } }, NOW)).toBeNull();
  expect(api.activeCapability({ enabled: false }, NOW)).toBeNull();
  expect([...api.workingIssueKeys([running, { ...running, status: { ...running.status, currentIssueKey: "" } }, { ...running, status: { ...running.status, currentIssueKey: "J-1", currentCapability: "Jira" } }, { ...running, status: { ...running.status, currentIssueKey: "E-1", currentCapability: "" } }], NOW)]).toEqual(["a-1", "e-1"]);
  expect(api.workingIssueKeys(null, NOW).size).toBe(0);
  expect(api.workingCapabilitiesByKey([{ ...running, status: { ...running.status, currentCapability: "" } }], NOW).size).toBe(0);
});

test("error helpers", () => {
  const withError = { name: "Steve", enabled: true, status: { heartbeatAt: fresh, lastError: { at: fresh, capability: "Builder", issueKey: "A-1", message: "boom" } } };
  expect(api.agentLastError(withError, NOW).message).toBe("boom");
  expect(api.agentLastError(null, NOW)).toBeNull();
  expect(api.agentLastError({ ...withError, enabled: false }, NOW)).toBeNull();
  expect(api.errorLines(withError.status.lastError, "Steve").filter(Boolean)).toHaveLength(5);
  expect(api.errorLines({ at: "bad" }, null).filter(Boolean)).toHaveLength(0);
  expect(api.errorLines(undefined).filter(Boolean)).toHaveLength(0);
  expect(api.agentsWithError([withError, { enabled: true }], NOW)).toHaveLength(1);
  expect(api.agentsWithError(null, NOW)).toEqual([]);
  expect(api.agentsWithErrorForIssue([withError], "a-1", NOW)).toHaveLength(1);
  expect(api.agentsWithErrorForIssue([withError], "b-2", NOW)).toHaveLength(0);
  expect(api.agentsWithErrorForIssue([withError], "", NOW)).toEqual([]);
});

test("jiraIssueUrl", () => {
  expect(api.jiraIssueUrl("http://j//", "A B")).toBe("http://j/browse/A%20B");
  expect(api.jiraIssueUrl(null, "A")).toBeNull();
  expect(api.jiraIssueUrl("http://j", "")).toBeNull();
});

test("approve requests post the mode as JSON", async () => {
  await api.approveTask("A-1", "queue");
  await api.approvePlan("A-1");
  expect(JSON.parse(fetchMock.mock.calls[0][1].body)).toEqual({ mode: "queue" });
  expect(JSON.parse(fetchMock.mock.calls[1][1].body)).toEqual({ mode: "run" });
});
