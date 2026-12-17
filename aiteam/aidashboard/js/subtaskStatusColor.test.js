import { test } from "vitest";
import assert from "node:assert/strict";
import { subtaskStatusClass, subtaskStatusLabel, subtaskBadgeClass, hasStartedSubtask, smallViewPctBadgeClass } from "./subtaskStatusColor.js";

test("done is green", () => {
  assert.match(subtaskStatusClass({ status: "Done", done: true }), /green/);
  assert.match(subtaskStatusClass({ status: "Closed", done: true }), /green/);
  assert.match(subtaskStatusClass({ status: "done" }), /green/);
});

test("in review / in progress are yellow", () => {
  assert.match(subtaskStatusClass({ status: "In Review" }), /yellow/);
  assert.match(subtaskStatusClass({ status: " in progress " }), /yellow/);
});

test("other statuses keep slate", () => {
  assert.match(subtaskStatusClass({ status: "To Do" }), /slate/);
  assert.match(subtaskStatusClass({}), /slate/);
});

test("merge requested replaces In Review label", () => {
  const sub = { status: "In Review", statusKey: "inreview", flags: ["Aiagent-Merge-Requested"] };
  assert.equal(subtaskStatusLabel(sub), "Merge requested");
  assert.equal(subtaskStatusLabel({ key: "A-1", status: "In Review", statusKey: "inreview" }, "aiagent-merge-requested", ["A-1"]), "Merge requested");
});

test("merge requested but not in review keeps status", () => {
  assert.equal(subtaskStatusLabel({ status: "In Progress", statusKey: "inprogress", flags: ["aiagent-merge-requested"] }), "In Progress");
});

test("in review without flag keeps In Review", () => {
  assert.equal(subtaskStatusLabel({ status: "In Review", statusKey: "inreview", flags: [] }), "In Review");
});

test("subtask badge: 0 done is grey", () => {
  assert.match(subtaskBadgeClass(0, 3), /slate/);
  assert.match(subtaskBadgeClass(1, 300), /yellow/);
});

test("subtask badge: partial is yellow/orange", () => {
  assert.match(subtaskBadgeClass(1, 3), /yellow/);
  assert.match(subtaskBadgeClass(299, 300), /yellow/);
});

test("subtask badge: all done is green", () => {
  assert.match(subtaskBadgeClass(3, 3), /green/);
});

const PURPLE = "bg-purple-100 text-purple-800 dark:bg-purple-900 dark:text-purple-200";

test("subtask badge: 0 done with In Progress subtask is purple", () => {
  assert.equal(subtaskBadgeClass(0, 3, [{ status: "In Progress", statusKey: "inprogress" }, { status: "To Do" }]), PURPLE);
  assert.equal(subtaskBadgeClass(0, 1, [{ status: "In Progress" }]), PURPLE);
});

test("subtask badge: 0 done with In Review subtask is purple", () => {
  assert.equal(subtaskBadgeClass(0, 2, [{ status: "In Review", statusKey: "inreview" }, { status: "To Do" }]), PURPLE);
});

test("subtask badge: 0 done with Merge requested subtask is purple", () => {
  const sub = { status: "In Review", statusKey: "inreview", flags: ["aiagent-merge-requested"] };
  assert.equal(subtaskStatusLabel(sub), "Merge requested");
  assert.equal(subtaskBadgeClass(0, 2, [sub, { status: "To Do" }]), PURPLE);
  assert.equal(subtaskBadgeClass(0, 1, [{ status: "Merge requested" }]), PURPLE);
});

test("subtask badge: 0 done with custom status is purple", () => {
  assert.equal(subtaskBadgeClass(0, 2, [{ status: "QA" }, { status: "Backlog" }]), PURPLE);
});

test("subtask badge: 0 done with only To Do / Backlog is grey", () => {
  const cls = subtaskBadgeClass(0, 2, [{ status: "To Do", statusKey: "todo" }, { status: "Backlog" }]);
  assert.match(cls, /slate/);
  assert.doesNotMatch(cls, /purple/);
});

test("subtask badge: 0 done with missing, null or empty subtasks is grey", () => {
  assert.match(subtaskBadgeClass(0, 3), /slate/);
  assert.match(subtaskBadgeClass(0, 3, null), /slate/);
  assert.match(subtaskBadgeClass(0, 3, []), /slate/);
});

test("subtask badge: partially done with others started stays orange, not purple", () => {
  const cls = subtaskBadgeClass(1, 3, [{ status: "Done", done: true }, { status: "In Progress" }, { status: "QA" }]);
  assert.match(cls, /yellow/);
  assert.doesNotMatch(cls, /purple/);
});

test("subtask badge: all done is green even with subtasks", () => {
  const cls = subtaskBadgeClass(2, 2, [{ status: "Done", done: true }, { status: "Done", done: true }]);
  assert.match(cls, /green/);
});

test("subtask with missing or empty status is not started", () => {
  assert.equal(hasStartedSubtask([{}, { status: "" }, { status: "  " }, null]), false);
  assert.match(subtaskBadgeClass(0, 2, [{}, { status: "" }]), /slate/);
});

test("hasStartedSubtask", () => {
  assert.equal(hasStartedSubtask([{ status: "To Do" }, { status: "In Progress" }]), true);
  assert.equal(hasStartedSubtask([{ status: "To Do" }, { status: "Backlog" }]), false);
  assert.equal(hasStartedSubtask([{ status: "Done", done: true }]), false);
  assert.equal(hasStartedSubtask(undefined), false);
  assert.equal(hasStartedSubtask([]), false);
});

test("smallViewPctBadgeClass", () => {
  const ORANGE = "bg-orange-100 text-orange-800 dark:bg-orange-900 dark:text-orange-200";
  const GREEN = subtaskBadgeClass(3, 3);
  const GREY = subtaskBadgeClass(0, 3);
  assert.equal(smallViewPctBadgeClass(0), GREY);
  for (const v of [0.5, 1, 50, 99, 99.5]) assert.equal(smallViewPctBadgeClass(v), ORANGE);
  assert.equal(smallViewPctBadgeClass(100), GREEN);
  for (const v of [undefined, null, NaN, "abc", "", -5, {}]) assert.equal(smallViewPctBadgeClass(v), GREY);
  for (const v of [0, 1, 50, 100, undefined]) assert.doesNotMatch(smallViewPctBadgeClass(v), /purple/);
});
