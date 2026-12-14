import test from "node:test";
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
