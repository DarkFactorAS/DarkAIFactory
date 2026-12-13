import test from "node:test";
import assert from "node:assert/strict";
import { DEFAULT_NEW_TASK_MODE, NEW_TASK_MODES, SPARRING_MODE, TASK_MODE, modeCreatesTask } from "./newTaskMode.js";

test("the dropdown lists Task first and Sparring second", () => {
  assert.deepEqual(
    NEW_TASK_MODES.map((m) => m.label),
    ["Task", "Sparring"],
  );
  assert.equal(DEFAULT_NEW_TASK_MODE, TASK_MODE);
});

test("only Task creates an AI task; Sparring does nothing yet", () => {
  assert.equal(modeCreatesTask(TASK_MODE), true);
  assert.equal(modeCreatesTask(SPARRING_MODE), false);
  assert.equal(modeCreatesTask(undefined), false);
});
