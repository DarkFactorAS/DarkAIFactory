import test from "node:test";
import assert from "node:assert/strict";
import { subtaskStatusClass } from "./subtaskStatusColor.js";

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
