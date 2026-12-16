import { test } from "node:test";
import assert from "node:assert/strict";
import {
  LEGACY_HIDDEN_PROJECTS_STORAGE_KEY as LEGACY,
  PROJECT_SELECTION_STORAGE_KEY as KEY,
  createProjectSelectionStore,
  projectKeysOf,
} from "./projectSelectionStore.js";

const memoryStorage = (initial = {}) => {
  const data = new Map(Object.entries(initial));
  return { getItem: (k) => data.get(k) ?? null, setItem: (k, v) => data.set(k, String(v)), data };
};

test("defaults to all projects selected", () => {
  const store = createProjectSelectionStore(memoryStorage());
  store.setProjects([{ projectKey: "B" }, { projectKey: "A" }]);
  const s = store.getSnapshot();
  assert.deepEqual(s.projects, ["A", "B"]);
  assert.deepEqual(s.selected, ["A", "B"]);
});

test("selection survives a reload", () => {
  const storage = memoryStorage();
  const first = createProjectSelectionStore(storage);
  first.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  first.toggle("A");
  const second = createProjectSelectionStore(storage);
  second.setProjects([{ projectKey: "A" }, { projectKey: "B" }, { projectKey: "C" }]);
  assert.deepEqual(second.getSnapshot().selected, ["B", "C"]);
  second.toggle("A");
  assert.deepEqual(second.getSnapshot().selected, ["A", "B", "C"]);
});

test("migrates the legacy hidden projects once", () => {
  const storage = memoryStorage({ [LEGACY]: JSON.stringify(["B", 3]) });
  const store = createProjectSelectionStore(storage);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  assert.deepEqual(store.getSnapshot().selected, ["A"]);
  assert.equal(storage.data.get(KEY), '["B"]');
  storage.setItem(LEGACY, '["A"]');
  assert.deepEqual(createProjectSelectionStore(storage).getSnapshot().hidden, ["B"]);
});

test("ignores corrupt storage and works without storage", () => {
  assert.deepEqual(createProjectSelectionStore(memoryStorage({ [KEY]: "{oops" })).getSnapshot().hidden, []);
  const store = createProjectSelectionStore(null);
  store.setProjects([{ projectKey: "A" }]);
  store.toggle("A");
  assert.deepEqual(store.getSnapshot().selected, []);
});

test("setSelected, selectAll and notifications", () => {
  const store = createProjectSelectionStore(memoryStorage());
  let calls = 0;
  const off = store.subscribe(() => calls++);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  assert.equal(calls, 1);
  store.setSelected(["B"]);
  assert.deepEqual(store.getSnapshot().selected, ["B"]);
  assert.equal(store.getSnapshot(), store.getSnapshot());
  store.selectAll();
  assert.deepEqual(store.getSnapshot().selected, ["A", "B"]);
  off();
  store.toggle("A");
  assert.equal(calls, 3);
});

test("projectKeysOf tolerates bad input", () => {
  assert.deepEqual(projectKeysOf(null), []);
  assert.deepEqual(projectKeysOf([{ projectKey: "A" }, {}, "A", null]), ["A"]);
});

test("filterAgentsByProjects keeps unlinked agents and agents with a selected project", async () => {
  const { filterAgentsByProjects } = await import("./projectSelectionStore.js");
  const agents = [
    { id: 1, projects: [] },
    { id: 2, projects: ["A"] },
    { id: 3, projects: ["B", "C"] },
    { id: 4 },
  ];
  const ids = (list) => list.map((a) => a.id);
  assert.deepEqual(ids(filterAgentsByProjects(agents, (k) => k === "C")), [1, 3, 4]);
  assert.deepEqual(ids(filterAgentsByProjects(agents, () => false)), [1, 4]);
  assert.equal(filterAgentsByProjects(null, () => true), null);
});

test("deselectAll hides every known project and selectAll restores them", () => {
  const storage = memoryStorage();
  const store = createProjectSelectionStore(storage);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  let notified = 0;
  store.subscribe(() => notified++);
  store.deselectAll();
  assert.deepEqual(store.getSnapshot().selected, []);
  assert.deepEqual(JSON.parse(storage.data.get(KEY)), ["A", "B"]);
  assert.ok(notified > 0);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }, { projectKey: "C" }]);
  assert.deepEqual(store.getSnapshot().selected, ["C"]);
  store.selectAll();
  assert.deepEqual(store.getSnapshot().selected, ["A", "B", "C"]);
});
