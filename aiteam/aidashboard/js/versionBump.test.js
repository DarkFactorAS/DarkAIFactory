// @vitest-environment node
import { test } from "vitest";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { bumpVersion } from "./versionBump.js";

test("bumpVersion increments", () => assert.equal(bumpVersion(0), 1));

const app = readFileSync(new URL("./App.jsx", import.meta.url), "utf8");
test("task view has no title, gear or editors", () => {
  assert.ok(!app.includes("activeAiTasksTitle"));
  assert.ok(!app.includes("Configure statuses and labels"));
});
test("config page saves bump versions passed to the task view", () => {
  assert.match(app, /<ActiveAiTasksPanel labelsVersion=\{labelsVersion\} tasksVersion=\{tasksVersion\}/);
  assert.match(app, /<AiLabelsEditor .*onSaved=\{handleLabelsSaved\}/);
});
