import { test } from "vitest";
import assert from "node:assert/strict";
import { shouldHideJiraPanel } from "./jiraPanelVisibility.js";

test("hidden when Jira is disabled", () => assert.equal(shouldHideJiraPanel({ enabled: false }, null, 0), true));
test("hidden when there are 0 issues", () => assert.equal(shouldHideJiraPanel({ enabled: true, issues: [] }, null, 0), true));
test("hidden when every issue is filtered out by project", () =>
  assert.equal(shouldHideJiraPanel({ enabled: true, issues: [{ key: "A-1" }] }, null, 0), true));
test("shown when some issues remain", () => assert.equal(shouldHideJiraPanel({ enabled: true }, null, 2), false));
test("shown on load error", () => assert.equal(shouldHideJiraPanel(undefined, "boom", 0), false));
