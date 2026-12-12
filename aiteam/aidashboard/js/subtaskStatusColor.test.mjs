import test from "node:test";
import assert from "node:assert/strict";
import { subtaskStatusClass, subtaskStatusLabel, subtaskBadgeClass } from "./subtaskStatusColor.js";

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
