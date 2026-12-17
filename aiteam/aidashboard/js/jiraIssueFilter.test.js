import { test } from "vitest";
import assert from "node:assert/strict";
import { filterVisibleIssues, isConnectCandidate, isIssueVisible, jiraIssuesUrl } from "./jiraIssueFilter.js";

const dw = { key: "DW-1", projectKeys: ["DFWEB"] };

test("hiding DFWEB hides its issue and showing it again restores it", () => {
  assert.equal(isIssueVisible(dw, (k) => k !== "DFWEB"), false);
  assert.equal(isIssueVisible(dw, () => true), true);
  assert.deepEqual(filterVisibleIssues([dw], (k) => k !== "DFWEB"), []);
});
test("issue with several project keys is hidden only when all are hidden", () => {
  const issue = { key: "DW-2", projectKeys: ["DFWEB", "OTHER"] };
  assert.equal(isIssueVisible(issue, (k) => k === "DFWEB"), true);
  assert.equal(isIssueVisible(issue, (k) => k === "OTHER"), true);
  assert.equal(isIssueVisible(issue, () => false), false);
});
test("empty projectKeys means hidden", () => assert.equal(isIssueVisible({ key: "DW-1", projectKeys: [] }, () => true), false));
test("missing projectKeys falls back to the key prefix", () => {
  const issue = { key: "AAA-3" };
  assert.equal(isIssueVisible(issue, (k) => k === "AAA"), true);
  assert.equal(isIssueVisible(issue, (k) => k !== "AAA"), false);
});
test("connect candidates match project keys ignoring case", () => {
  assert.equal(isConnectCandidate({ projectKey: "dfweb" }, dw), true);
  assert.equal(isConnectCandidate({ projectKey: "DW" }, dw), false);
});
test("jiraIssuesUrl has no query without hidden projects", () => assert.equal(jiraIssuesUrl([]), "/api/jira/issues"));
test("jiraIssuesUrl encodes hidden projects", () =>
  assert.equal(jiraIssuesUrl(["DFWEB", "FOO"]), "/api/jira/issues?hiddenProjects=DFWEB%2CFOO"));
