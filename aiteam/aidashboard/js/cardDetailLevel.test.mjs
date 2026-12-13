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

test("truncateTitle returns empty string for null, undefined and empty", () => {
  assert.equal(mod.truncateTitle(null), "");
  assert.equal(mod.truncateTitle(undefined), "");
  assert.equal(mod.truncateTitle(""), "");
});

test("truncateTitle leaves a title of exactly 20 chars unchanged", () => {
  const title = "a".repeat(20);
  assert.equal(mod.truncateTitle(title), title);
});

test("truncateTitle cuts a 21 char title to 20 chars plus ellipsis", () => {
  assert.equal(mod.truncateTitle("a".repeat(21)), "a".repeat(20) + "…");
});

test("truncateTitle truncates a long title", () => {
  const title = "Add a very long summary that should be shortened on small cards";
  assert.equal(mod.truncateTitle(title), "Add a very long summ…");
  assert.equal(mod.truncateTitle(title, 5), "Add a…");
});

test("truncateTitle caps at max characters and appends an ellipsis", async () => {
  const { truncateTitle } = await import("./cardDetailLevel.js");
  assert.equal(truncateTitle("short", 20), "short");
  assert.equal(truncateTitle("a".repeat(20), 20), "a".repeat(20));
  assert.equal(truncateTitle("a".repeat(25), 20), "a".repeat(20) + "…");
});

// There is no App render harness; these assertions check the card layout in the App source (DFAI-383).
const { readFileSync } = await import("node:fs");
const appSource = readFileSync(new URL("./App.jsx", import.meta.url), "utf8");

test("App: percentage shows only in small view and only when subtaskTotal > 0", () => {
  assert.match(appSource, /layout\.level === "small" && task\.subtaskTotal > 0/);
  assert.match(appSource, /data-testid="ai-task-pct"/);
});

test("App: subtask badge, toggle and list are hidden in small view", () => {
  for (const id of ["ai-task-subtask-badge", "ai-task-subtasks-toggle", "ai-task-subtasks"]) {
    const idx = appSource.indexOf(`data-testid="${id}"`);
    assert.ok(idx > 0, id);
    const before = appSource.slice(0, idx);
    const guard = before.lastIndexOf('layout.level !== "small" && task.subtaskTotal > 0');
    assert.ok(guard > 0 && idx - guard < 1500, `${id} guarded by non-small check`);
  }
});

test("App: small view truncates the title to 20 chars", () => {
  assert.match(appSource, /truncateTitle\(task\.summary, 20\)/);
});

test("App: right group (with status) is used by small, medium and full", () => {
  assert.equal((appSource.match(/\{rightGroup\}/g) ?? []).length, 3);
});
