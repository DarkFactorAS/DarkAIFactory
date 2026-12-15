import test from "node:test";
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
