import { test } from "vitest";
import assert from "node:assert/strict";
import { needsCloserLookBadge } from "./needsCloserLookBadge.js";

const labels = { readyToMergeLabel: "aiagent-ready-to-merge", failureLabel: "aiagent-failed", mergeRequestedLabel: "aiagent-merge-requested" };
const task = (over) => ({ reviewResolved: 2, reviewTotal: 2, labels: [], ...over });

test("x==x without ready label shows badge", () => assert.equal(needsCloserLookBadge(task({}), labels), true));
test("x==x with ready label hides badge", () =>
  assert.equal(needsCloserLookBadge(task({ labels: ["aiagent-ready-to-merge"] }), labels), false));
test("x<y hides badge", () => assert.equal(needsCloserLookBadge(task({ reviewResolved: 1 }), labels), false));
test("no counts hides badge", () => assert.equal(needsCloserLookBadge({ labels: [] }, labels), false));
test("failed label shows badge even when ready", () =>
  assert.equal(needsCloserLookBadge(task({ labels: ["aiagent-ready-to-merge", "AIAGENT-FAILED"] }), labels), true));
test("merge requested hides badge", () =>
  assert.equal(needsCloserLookBadge(task({ labels: ["aiagent-merge-requested"] }), labels), false));
