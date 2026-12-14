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

const mod = await import("./taskFilter.js");
const { TASK_FILTER_STORAGE_KEY: KEY } = mod;
const ALL = { sparring: true, tasks: true };

test("defaults to all on when nothing is stored", () => {
  installStorage();
  assert.deepEqual(mod.loadTaskFilter(), ALL);
});

test("save and load round-trip", () => {
  const data = installStorage();
  for (const f of [ALL, { sparring: false, tasks: true }, { sparring: true, tasks: false }, { sparring: false, tasks: false }]) {
    mod.saveTaskFilter(f);
    assert.equal(data.get(KEY), JSON.stringify(f));
    assert.deepEqual(mod.loadTaskFilter(), f);
  }
});

test("saving garbage stores the default", () => {
  const data = installStorage();
  mod.saveTaskFilter({ sparring: "no" });
  assert.deepEqual(JSON.parse(data.get(KEY)), ALL);
});

test("garbage stored values fall back to the default", () => {
  for (const bad of ["not json", "null", "42", '"x"', "{}", '{"sparring":false}', '{"sparring":"false","tasks":true}', "[]", ""]) {
    installStorage({ [KEY]: bad });
    assert.deepEqual(mod.loadTaskFilter(), ALL, bad);
  }
});

test("storage exceptions are swallowed", () => {
  globalThis.window = {
    localStorage: {
      getItem: () => { throw new Error("blocked"); },
      setItem: () => { throw new Error("blocked"); },
    },
  };
  assert.deepEqual(mod.loadTaskFilter(), ALL);
  assert.doesNotThrow(() => mod.saveTaskFilter(ALL));
});

test("normalizeTaskFilter accepts objects and JSON strings, returns fresh objects", () => {
  assert.deepEqual(mod.normalizeTaskFilter({ sparring: false, tasks: true, extra: 1 }), { sparring: false, tasks: true });
  assert.deepEqual(mod.normalizeTaskFilter('{"sparring":true,"tasks":false}'), { sparring: true, tasks: false });
  assert.deepEqual(mod.normalizeTaskFilter(null), ALL);
  assert.deepEqual(mod.normalizeTaskFilter(undefined), ALL);
  assert.notEqual(mod.normalizeTaskFilter(null), mod.DEFAULT_TASK_FILTER);
});

test("isAllOn is derived", () => {
  assert.equal(mod.isAllOn(ALL), true);
  assert.equal(mod.isAllOn({ sparring: true, tasks: false }), false);
  assert.equal(mod.isAllOn({ sparring: false, tasks: false }), false);
});

test("toggleFilter transitions", () => {
  const off = { sparring: false, tasks: false };
  assert.deepEqual(mod.toggleFilter(ALL, "all"), off);
  assert.deepEqual(mod.toggleFilter(off, "all"), ALL);
  assert.deepEqual(mod.toggleFilter({ sparring: true, tasks: false }, "all"), ALL);
  const a = mod.toggleFilter(ALL, "sparring");
  assert.deepEqual(a, { sparring: false, tasks: true });
  assert.equal(mod.isAllOn(a), false);
  assert.equal(mod.isAllOn(mod.toggleFilter(ALL, "tasks")), false);
  const both = mod.toggleFilter(mod.toggleFilter(off, "sparring"), "tasks");
  assert.deepEqual(both, ALL);
  assert.equal(mod.isAllOn(both), true);
  assert.deepEqual(mod.toggleFilter({ sparring: false, tasks: true }, "bogus"), { sparring: false, tasks: true });
});

test("toggleFilter does not mutate its input", () => {
  const input = { sparring: true, tasks: true };
  const out = mod.toggleFilter(input, "all");
  assert.deepEqual(input, ALL);
  assert.notEqual(out, input);
});

const backlog = { key: "B", statusKey: "Backlog", flags: [] };
const sparBacklog = { key: "SB", statusKey: "Backlog", flags: ["aiagent-sparring"] };
const approved = { key: "AP", statusKey: "Selected", flags: ["aiagent-sparring", "aiagent-sparring-approved"] };
const normal = { key: "N", statusKey: "InProgress", flags: [] };
const fixtures = [backlog, sparBacklog, approved, normal];
const keys = (list) => list.map((t) => t.key);

test("filterTasks on/on returns everything as a new array", () => {
  const out = mod.filterTasks(fixtures, ALL);
  assert.deepEqual(keys(out), ["B", "SB", "AP", "N"]);
  assert.notEqual(out, fixtures);
});

test("filterTasks sparring only", () => {
  assert.deepEqual(keys(mod.filterTasks(fixtures, { sparring: true, tasks: false })), ["SB", "AP"]);
});

test("filterTasks tasks only", () => {
  assert.deepEqual(keys(mod.filterTasks(fixtures, { sparring: false, tasks: true })), ["AP", "N"]);
});

test("filterTasks off/off returns nothing", () => {
  assert.deepEqual(mod.filterTasks(fixtures, { sparring: false, tasks: false }), []);
});

test("filterTasks tolerates null and undefined lists", () => {
  assert.deepEqual(mod.filterTasks(null, ALL), []);
  assert.deepEqual(mod.filterTasks(undefined, { sparring: true, tasks: false }), []);
});
