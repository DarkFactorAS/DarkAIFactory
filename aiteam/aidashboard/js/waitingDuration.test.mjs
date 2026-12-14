import test from "node:test";
import assert from "node:assert/strict";
import { waitingDuration } from "./waitingDuration.js";

const since = "2026-01-01T10:00:00Z";
const at = (min) => new Date(Date.parse(since) + min * 60000);

test("minutes under one hour", () => assert.equal(waitingDuration(since, at(45), 60).text, "45m"));
test("hours and minutes", () => assert.equal(waitingDuration(since, at(135), 60).text, "2h 15m"));
test("days and hours", () => assert.equal(waitingDuration(since, at(3 * 1440 + 4 * 60 + 5), 60).text, "3d 4h"));
test("exactly at threshold is not over", () => assert.equal(waitingDuration(since, at(60), 60).overThreshold, false));
test("over threshold", () => assert.equal(waitingDuration(since, at(61), 60).overThreshold, true));
test("missing waitingSince", () => {
  assert.equal(waitingDuration(undefined, at(5), 60), null);
  assert.equal(waitingDuration(null, at(5), 60), null);
});
test("missing threshold defaults to 60", () => {
  assert.equal(waitingDuration(since, at(60), undefined).overThreshold, false);
  assert.equal(waitingDuration(since, at(61), undefined).overThreshold, true);
});
