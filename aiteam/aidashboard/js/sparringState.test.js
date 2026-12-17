import { test } from "vitest";
import assert from "node:assert/strict";
import {
  SPARRING_APPROVED_FLAG,
  SPARRING_FLAG,
  SPARRING_READY_FLAG,
  TECH_DISCUSSION_FLAG,
  sparringState,
} from "./sparringState.js";

test("a normal task has no sparring state", () => {
  assert.equal(sparringState(["aiagent-analyzed"]), null);
  assert.equal(sparringState(undefined), null);
});

test("a sparring task is discussed until the Tech lead has no more questions", () => {
  assert.equal(sparringState([SPARRING_FLAG, TECH_DISCUSSION_FLAG]).phase, "discussing");
  assert.equal(sparringState([SPARRING_FLAG]).canApprove, false);
});

test("Approve Plan is offered only when ready and no comment awaits a reply", () => {
  const ready = sparringState([SPARRING_FLAG, SPARRING_READY_FLAG]);
  assert.equal(ready.phase, "ready");
  assert.equal(ready.canApprove, true);
  assert.equal(sparringState([SPARRING_FLAG, SPARRING_READY_FLAG, TECH_DISCUSSION_FLAG]).canApprove, false);
});

test("an approved plan cannot be approved again", () => {
  const approved = sparringState([SPARRING_FLAG, SPARRING_READY_FLAG, SPARRING_APPROVED_FLAG]);
  assert.equal(approved.phase, "approved");
  assert.equal(approved.canApprove, false);
});

test("awaitingUser: sparring without tech-discussion flag is waiting, even when not ready", () => {
  assert.equal(sparringState([SPARRING_FLAG]).awaitingUser, true);
  assert.equal(sparringState([SPARRING_FLAG]).canApprove, false);
  assert.equal(sparringState([SPARRING_FLAG, SPARRING_READY_FLAG]).awaitingUser, true);
});

test("awaitingUser: tech-discussion flag or approved is not waiting", () => {
  assert.equal(sparringState([SPARRING_FLAG, TECH_DISCUSSION_FLAG]).awaitingUser, false);
  assert.equal(sparringState([SPARRING_FLAG, SPARRING_READY_FLAG, TECH_DISCUSSION_FLAG]).awaitingUser, false);
  assert.equal(sparringState([SPARRING_FLAG, SPARRING_READY_FLAG, SPARRING_APPROVED_FLAG]).awaitingUser, false);
  assert.equal(sparringState([SPARRING_FLAG, SPARRING_APPROVED_FLAG]).awaitingUser, false);
});

test("awaitingUser matches C# TaskWaiting for every flag combination", () => {
  for (let m = 0; m < 16; m++) {
    const flags = [];
    if (m & 1) flags.push(SPARRING_FLAG);
    if (m & 2) flags.push(TECH_DISCUSSION_FLAG);
    if (m & 4) flags.push(SPARRING_APPROVED_FLAG);
    if (m & 8) flags.push(SPARRING_READY_FLAG);
    const expected = !!(m & 1) && !(m & 2) && !(m & 4);
    assert.equal(sparringState(flags)?.awaitingUser ?? false, expected, flags.join(","));
  }
});
