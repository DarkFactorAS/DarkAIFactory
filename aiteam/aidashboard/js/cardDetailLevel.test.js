// @vitest-environment node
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

// There is no App render harness (App.jsx needs React and a bundler), so these tests slice the card
// markup out of the App source per layout and check the rendered structure of each slice (DFAI-383).
const { readFileSync } = await import("node:fs");
const appSource = readFileSync(new URL("./TaskCard.jsx", import.meta.url), "utf8");

// Returns the source from `start` through the parenthesis/brace that balances the first opener at or after `open`.
function balanced(src, start, open = start) {
  const pairs = { "(": ")", "{": "}" };
  let i = open;
  while (!pairs[src[i]]) i++;
  const stack = [];
  for (; i < src.length; i++) {
    const c = src[i];
    if (pairs[c]) stack.push(pairs[c]);
    else if (c === stack[stack.length - 1]) {
      stack.pop();
      if (stack.length === 0) return src.slice(start, i + 1);
    }
  }
  throw new Error("unbalanced source");
}

const cardStart = appSource.indexOf('data-testid="ai-task-card"');
assert.ok(cardStart > 0, "task card found");
const smallAt = appSource.indexOf('layout.level === "small" ? (', cardStart);
const mediumAt = appSource.indexOf('layout.level === "medium" ? (', smallAt);
const fullAt = appSource.indexOf(") : (", mediumAt);
assert.ok(cardStart < smallAt && smallAt < mediumAt && mediumAt < fullAt, "layout branches found in order");
const SUBTASK_GUARD = 'layout.level !== "small" && task.subtaskTotal > 0 && (() => {';
const guardAt = appSource.indexOf(SUBTASK_GUARD, fullAt);
assert.ok(guardAt > fullAt, "subtask guard follows the layout branches");

const branches = {
  small: appSource.slice(smallAt, mediumAt),
  medium: appSource.slice(mediumAt, fullAt),
  full: appSource.slice(fullAt, guardAt),
};

// Each guarded block: from the guard through the end of its IIFE.
const guardedBlocks = [];
for (let at = appSource.indexOf(SUBTASK_GUARD); at !== -1; at = appSource.indexOf(SUBTASK_GUARD, at + 1)) {
  guardedBlocks.push(balanced(appSource, at, at + SUBTASK_GUARD.indexOf("(() =>")));
}

test("App: percentage is created only in small view and only when subtaskTotal > 0", () => {
  const at = appSource.indexOf("const pctLabel =");
  assert.ok(at > 0);
  const decl = appSource.slice(at, appSource.indexOf("const rightGroup", at));
  assert.match(decl, /^const pctLabel = layout\.level === "small" && task\.subtaskTotal > 0 \? \(/);
  assert.match(decl, /data-testid="ai-task-pct"/);
  assert.match(decl, /\) : null;\s*$/);
});

test("App: percentage label is rendered in the right group of every layout", () => {
  const groupAt = appSource.indexOf("const rightGroup =");
  const group = balanced(appSource, groupAt, groupAt + "const rightGroup = ".length);
  assert.match(group, /\{pctLabel\}/);
  // pctLabel only renders in small view; every layout renders the right group.
  for (const [level, markup] of Object.entries(branches)) {
    assert.equal((markup.match(/\{rightGroup\}/g) ?? []).length, 1, `${level} layout renders the right group once`);
  }
});

test("App: subtask badge, toggle and list are rendered only inside the non-small guard", () => {
  assert.equal(guardedBlocks.length, 2, "two guarded subtask blocks");
  const [badgeBlock, listBlock] = guardedBlocks;
  assert.match(badgeBlock, /data-testid="ai-task-subtask-badge"/);
  assert.match(badgeBlock, /data-testid="ai-task-subtasks-toggle"/);
  assert.match(listBlock, /data-testid="ai-task-subtasks"/);
  // Not rendered anywhere else, in particular not inside the small layout branch.
  for (const id of ["ai-task-subtask-badge", "ai-task-subtasks-toggle", "ai-task-subtasks"]) {
    const total = appSource.split(`data-testid="${id}"`).length - 1;
    assert.equal(total, 1, `${id} appears exactly once in TaskCard.jsx`);
    assert.ok(!branches.small.includes(`data-testid="${id}"`), `${id} not in small branch`);
  }
});

test("App: subtask badge and list show the subtask totals", () => {
  const [badgeBlock] = guardedBlocks;
  assert.match(badgeBlock, /\{task\.subtaskTotal\} \{task\.subtaskTotal === 1 \? "subtask" : "subtasks"\}/);
  assert.match(badgeBlock, /\$\{task\.subtaskDone\} of \$\{task\.subtaskTotal\} subtasks completed/);
});

test("App: small view truncates the title to 20 chars, medium and full show the whole title", () => {
  assert.match(branches.small, /truncateTitle\(task\.summary, 20\)/);
  assert.doesNotMatch(branches.medium, /truncateTitle/);
  assert.doesNotMatch(branches.full, /truncateTitle/);
  assert.match(branches.medium, /\{task\.summary\}/);
  assert.match(branches.full, /\{task\.summary\}/);
});
