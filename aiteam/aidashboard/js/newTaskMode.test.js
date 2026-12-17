import { test } from "vitest";
import assert from "node:assert/strict";
import { DEFAULT_NEW_TASK_MODE, NEW_TASK_MODES, SPARRING_MODE, TASK_MODE, newTaskBody, newTaskMode } from "./newTaskMode.js";

test("the dropdown lists Task first and Sparring second", () => {
  assert.deepEqual(
    NEW_TASK_MODES.map((m) => m.label),
    ["Task", "Sparring"],
  );
  assert.equal(DEFAULT_NEW_TASK_MODE, SPARRING_MODE);
});

test("the request body carries the mode; unknown modes create a normal task", () => {
  assert.deepEqual(newTaskBody(SPARRING_MODE, "P", "t", "d"), { projectKey: "P", title: "t", description: "d", mode: "sparring" });
  assert.equal(newTaskBody(TASK_MODE, "P", "t", "d").mode, "task");
  assert.equal(newTaskBody("chat", "P", "t", "d").mode, "task");
});

test("sparring has its own button label", () => {
  assert.equal(newTaskMode(SPARRING_MODE).submitLabel, "Start sparring");
  assert.equal(newTaskMode(TASK_MODE).submitLabel, "Create task");
});
