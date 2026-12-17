import { test } from "vitest";
import assert from "node:assert/strict";
import { splitBacklog } from "./backlogSplit.js";

const t = (key, statusKey, parentKey) => ({ key, statusKey, parentKey });
const keys = (l) => l.map((x) => x.key);

test("backlog parent only in backlog, others only in center", () => {
  const { backlog, center } = splitBacklog([t("A-1", "Backlog"), t("A-2", "Selected"), t("A-3", "Backlog")]);
  assert.deepEqual(keys(backlog), ["A-1", "A-3"]);
  assert.deepEqual(keys(center), ["A-2"]);
});

test("no backlog tasks gives empty backlog", () => {
  const { backlog, center } = splitBacklog([t("A-1", "Selected")]);
  assert.deepEqual(backlog, []);
  assert.deepEqual(keys(center), ["A-1"]);
});

test("subtasks of a backlog parent leave the center whatever their status", () => {
  const { backlog, center } = splitBacklog([
    t("A-1", "Backlog"), t("A-2", "In Progress", "A-1"), t("A-3", "Backlog", "a-1"), t("A-4", "Done", "A-2"), t("A-5", "Selected"),
  ]);
  assert.deepEqual(keys(backlog), ["A-1"]);
  assert.deepEqual(keys(center), ["A-5"]);
});

test("backlog subtask of a non-backlog parent stays in the center", () => {
  const { backlog, center } = splitBacklog([t("A-1", "Selected"), t("A-2", "Backlog", "A-1")]);
  assert.deepEqual(backlog, []);
  assert.deepEqual(keys(center), ["A-1", "A-2"]);
});

test("null input and parent cycles are safe", () => {
  assert.deepEqual(splitBacklog(null), { backlog: [], center: [] });
  const { center } = splitBacklog([t("A-1", "Selected", "A-2"), t("A-2", "Selected", "A-1")]);
  assert.equal(center.length, 2);
});
