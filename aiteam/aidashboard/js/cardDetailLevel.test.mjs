import test from "node:test";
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

const mod = await import("./cardDetailLevel.js");
const { CARD_DETAIL_LEVEL_STORAGE_KEY: KEY } = mod;

test("defaults to full when nothing is stored", () => {
  installStorage();
  assert.equal(mod.readStoredDetailLevel(), "full");
});

test("persists and reads back each level", () => {
  const data = installStorage();
  for (const level of ["full", "medium", "small"]) {
    mod.storeDetailLevel(level);
    assert.equal(data.get(KEY), level);
    assert.equal(mod.readStoredDetailLevel(), level);
  }
});

test("invalid stored value falls back to full", () => {
  for (const bad of ["huge", "", "MEDIUM", "null"]) {
    installStorage({ [KEY]: bad });
    assert.equal(mod.readStoredDetailLevel(), "full");
  }
  assert.equal(mod.normalizeDetailLevel(undefined), "full");
});

test("storing an invalid level stores full", () => {
  const data = installStorage();
  mod.storeDetailLevel("bogus");
  assert.equal(data.get(KEY), "full");
});

test("blocked storage falls back to full", () => {
  globalThis.window = { localStorage: { getItem() { throw new Error("blocked"); }, setItem() { throw new Error("blocked"); } } };
  assert.equal(mod.readStoredDetailLevel(), "full");
  mod.storeDetailLevel("small");
});

test("layout per level", () => {
  assert.deepEqual(mod.detailLevelLayout("full"), { level: "full", jiraKey: true, description: true, editIcon: true, lines: 0 });
  assert.deepEqual(mod.detailLevelLayout("medium"), { level: "medium", jiraKey: true, description: true, editIcon: true, lines: 3 });
  assert.deepEqual(mod.detailLevelLayout("small"), { level: "small", jiraKey: false, description: false, editIcon: false, lines: 1 });
  assert.equal(mod.detailLevelLayout("nope").level, "full");
});
