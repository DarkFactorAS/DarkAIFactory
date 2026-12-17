// @vitest-environment node
import { test } from "vitest";
import { readFileSync } from "node:fs";
import assert from "node:assert/strict";
import { waitingForInput } from "./waitingForInput.js";

const al = { approvalLabel: "aiagent-awaiting-approval", needsCloserLookLabel: "aiagent-needs-closer-look" };

test("approval label", () => assert.equal(waitingForInput(["aiagent-awaiting-approval"], al, false), true));
test("sparring awaitingUser", () => assert.equal(waitingForInput([], al, true), true));
test("needs closer look label (case-insensitive)", () =>
  assert.equal(waitingForInput(["AIAGENT-Needs-Closer-Look"], al, false), true));
test("none", () => assert.equal(waitingForInput(["other"], al, false), false));
test("missing labels", () => assert.equal(waitingForInput(undefined, undefined, undefined), false));
test("sparring not awaiting user", () => assert.equal(waitingForInput([], al, false), false));
test("review stuck flag, default key when config lacks it", () =>
  assert.equal(waitingForInput(["aiagent-review-stuck"], al, false), true));
test("review stuck flag from config", () =>
  assert.equal(waitingForInput(["custom-stuck"], { ...al, reviewStuckLabel: "custom-stuck" }, false), true));

test("done task with waiting flags is not waiting", () => {
  assert.equal(waitingForInput(["aiagent-awaiting-approval", "aiagent-review-stuck"], al, true, true), false);
  assert.equal(waitingForInput(["aiagent-needs-closer-look"], al, false, true), false);
});
// waitingForInput only sees labels/awaitingUser/done, so a non-null waitingSince is gated in TaskCard itself.
// node:test cannot import JSX, so assert on the TaskCard source that the icon predicate keeps the !task.done guard
// (covers the waitingSince path that waitingForInput does not).
test("TaskCard icon predicate excludes done tasks even when waitingSince is set", () => {
  const src = readFileSync(new URL("./TaskCard.jsx", import.meta.url), "utf8");
  const m = src.match(/const waitingIconShown = ([^;]+);/);
  assert.ok(m, "waitingIconShown predicate not found");
  const predicate = m[1];
  assert.match(predicate, /!task\.done\s*&&\s*\(\s*waitingForInput\s*\|\|\s*taskWaitingSince\s*\)/);
  const waitingIconShown = (task, waitingForInput, taskWaitingSince) =>
    new Function("task", "waitingForInput", "taskWaitingSince", "layout", `return ${predicate};`)(
      task, waitingForInput, taskWaitingSince, { level: "small" });
  const waitingSince = "2026-01-01T00:00:00.000Z";
  assert.equal(Boolean(waitingIconShown({ done: true, waitingSince }, false, waitingSince)), false);
  assert.equal(Boolean(waitingIconShown({ done: false, waitingSince }, false, waitingSince)), true);
});
test("non-done tasks unchanged", () => {
  assert.equal(waitingForInput(["aiagent-awaiting-approval"], al, false, false), true);
  assert.equal(waitingForInput([], al, true, undefined), true);
  assert.equal(waitingForInput(["other"], al, false, false), false);
});
