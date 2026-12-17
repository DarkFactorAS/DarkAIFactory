import { test } from "vitest";
import assert from "node:assert/strict";

function installStorage(initial = {}) {
  const data = new Map(Object.entries(initial));
  globalThis.window = {
    localStorage: {
      getItem: (k) => (data.has(k) ? data.get(k) : null),
      setItem: (k, v) => data.set(k, String(v)),
    },
  };
  return data;
}

const mod = await import("./taskSortMode.js");
const KEY = mod.TASK_SORT_STORAGE_KEY;

test("defaults to id when nothing is stored", () => {
  installStorage();
  assert.equal(mod.readStoredTaskSortMode(), "id");
});

test("invalid stored value falls back to id", () => {
  installStorage({ [KEY]: "bogus" });
  assert.equal(mod.readStoredTaskSortMode(), "id");
});

test("stored status survives a reload", () => {
  const data = installStorage();
  mod.storeTaskSortMode("status");
  assert.equal(data.get(KEY), "status");
  assert.equal(mod.readStoredTaskSortMode(), "status");
});
