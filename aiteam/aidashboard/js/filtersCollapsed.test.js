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

const mod = await import("./filtersCollapsed.js");
const KEY = mod.FILTERS_COLLAPSED_STORAGE_KEY;

test("missing value is open", () => {
  installStorage();
  assert.equal(mod.readStoredFiltersCollapsed(), false);
});

test("'true' is collapsed", () => {
  installStorage({ [KEY]: "true" });
  assert.equal(mod.readStoredFiltersCollapsed(), true);
});

test("'false' is open", () => {
  installStorage({ [KEY]: "false" });
  assert.equal(mod.readStoredFiltersCollapsed(), false);
});

test("garbage is open", () => {
  installStorage({ [KEY]: "bogus" });
  assert.equal(mod.readStoredFiltersCollapsed(), false);
});

test("getItem throwing is open", () => {
  globalThis.window = { localStorage: { getItem: () => { throw new Error("blocked"); } } };
  assert.equal(mod.readStoredFiltersCollapsed(), false);
});

test("setItem throwing does not throw", () => {
  globalThis.window = { localStorage: { setItem: () => { throw new Error("blocked"); } } };
  assert.doesNotThrow(() => mod.storeFiltersCollapsed(true));
});

test("store/read round-trip", () => {
  const data = installStorage();
  mod.storeFiltersCollapsed(true);
  assert.equal(data.get(KEY), "true");
  assert.equal(mod.readStoredFiltersCollapsed(), true);
  mod.storeFiltersCollapsed(false);
  assert.equal(data.get(KEY), "false");
  assert.equal(mod.readStoredFiltersCollapsed(), false);
});
