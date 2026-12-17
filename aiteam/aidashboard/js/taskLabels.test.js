import { test } from "vitest";
import assert from "node:assert/strict";
import { activeLabels } from "./taskLabels.js";

test("returns active labels such as aiagent-picked", () =>
  assert.deepEqual(activeLabels(["aiagent-picked", "aiagent-failed"]), ["aiagent-picked", "aiagent-failed"]));
test("empty or missing flags give no labels", () => {
  assert.deepEqual(activeLabels([]), []);
  assert.deepEqual(activeLabels(undefined), []);
  assert.deepEqual(activeLabels(null), []);
});
test("drops blanks and case-insensitive duplicates", () =>
  assert.deepEqual(activeLabels(["a", " ", "A", null, "b"]), ["a", "b"]));
