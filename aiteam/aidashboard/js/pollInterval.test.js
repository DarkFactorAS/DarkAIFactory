import { test } from "vitest";
import assert from "node:assert/strict";
import {
  DEFAULT_POLL_INTERVAL_SECONDS,
  pollIntervalToSeconds,
  secondsToPollInterval,
  validatePollInterval,
} from "./pollInterval.js";

test("loads seconds in the largest evenly dividing unit", () => {
  assert.deepEqual(secondsToPollInterval(30), { value: "30", unit: "seconds" });
  assert.deepEqual(secondsToPollInterval(120), { value: "2", unit: "minutes" });
  assert.deepEqual(secondsToPollInterval(3600), { value: "1", unit: "hours" });
  assert.deepEqual(secondsToPollInterval(90), { value: "90", unit: "seconds" });
  assert.deepEqual(secondsToPollInterval(86400), { value: "24", unit: "hours" });
});

test("missing value falls back to the default", () => {
  assert.deepEqual(secondsToPollInterval(undefined), { value: String(DEFAULT_POLL_INTERVAL_SECONDS), unit: "seconds" });
});

test("round trip keeps seconds", () => {
  for (const s of [5, 30, 90, 120, 3600, 5400, 7200, 86400]) {
    const { value, unit } = secondsToPollInterval(s);
    assert.equal(pollIntervalToSeconds(value, unit), s);
  }
});

test("validation limits", () => {
  assert.equal(validatePollInterval("5", "seconds"), null);
  assert.equal(validatePollInterval("86400", "seconds"), null);
  assert.equal(validatePollInterval("24", "hours"), null);
  assert.equal(validatePollInterval("1", "minutes"), null);
  assert.ok(validatePollInterval("4", "seconds"));
  assert.ok(validatePollInterval("25", "hours"));
  assert.ok(validatePollInterval("86401", "seconds"));
  assert.ok(validatePollInterval("1.5", "seconds"));
  assert.equal(validatePollInterval("0.5", "minutes"), null);
  assert.ok(validatePollInterval("", "seconds"));
  assert.ok(validatePollInterval("abc", "seconds"));
});

test("3 s and empty input are rejected, 120 s loads as 2 minutes and converts back", () => {
  assert.ok(validatePollInterval("3", "seconds"));
  assert.ok(validatePollInterval("", "minutes"));
  assert.deepEqual(secondsToPollInterval(120), { value: "2", unit: "minutes" });
  assert.equal(pollIntervalToSeconds("2", "minutes"), 120);
  assert.equal(pollIntervalToSeconds("1", "hours"), 3600);
});
