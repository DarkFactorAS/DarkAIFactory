import { test } from "vitest";
import assert from "node:assert/strict";
import { subtaskStatusClass, subtaskStatusLabel } from "./subtaskStatusColor.js";

// The overlay's subtask rows use these helpers; a done subtask is green and shows its status name.
test("subtask row helpers for the task overlay", () => {
  const sub = { key: "P-2", summary: "Child", status: "Done", statusKey: "Done", done: true };
  assert.match(subtaskStatusClass(sub), /green/);
  assert.equal(subtaskStatusLabel(sub), "Done");
});
