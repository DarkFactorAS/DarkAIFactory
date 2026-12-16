// Framework-free store behind the global project filter. It keeps the projects switched OFF (so a newly added project
// is on by default) in localStorage under PROJECT_SELECTION_STORAGE_KEY. On first use the hidden projects of the old
// Jira panel filter (`aidashboard.jiraHiddenProjects`) are migrated; the old key is left untouched.
export const PROJECT_SELECTION_STORAGE_KEY = "aidashboard.projectSelection";
export const LEGACY_HIDDEN_PROJECTS_STORAGE_KEY = "aidashboard.jiraHiddenProjects";

const cleanKeys = (value) =>
  Array.isArray(value) ? [...new Set(value.filter((key) => typeof key === "string" && key !== ""))] : [];

function readKeys(storage, storageKey) {
  try {
    const raw = storage?.getItem(storageKey);
    return raw == null ? null : cleanKeys(JSON.parse(raw));
  } catch {
    return null;
  }
}

export function loadHiddenProjects(storage) {
  const current = readKeys(storage, PROJECT_SELECTION_STORAGE_KEY);
  if (current) return current;
  const migrated = readKeys(storage, LEGACY_HIDDEN_PROJECTS_STORAGE_KEY) ?? [];
  saveHiddenProjects(storage, migrated);
  return migrated;
}

export function saveHiddenProjects(storage, hidden) {
  try {
    storage?.setItem(PROJECT_SELECTION_STORAGE_KEY, JSON.stringify(hidden));
  } catch {
    // storage may be blocked; the selection then only lasts for this page
  }
}

// The project keys out of a /api/settings/projects response: sorted, unique, blanks dropped.
export function projectKeysOf(rows) {
  if (!Array.isArray(rows)) return [];
  const keys = rows.map((row) => (typeof row === "string" ? row : row?.projectKey));
  return cleanKeys(keys).sort();
}

export function createProjectSelectionStore(storage) {
  let hidden = loadHiddenProjects(storage);
  let projects = [];
  const listeners = new Set();
  let snapshot = null;
  const emit = () => {
    snapshot = null;
    listeners.forEach((listener) => listener());
  };
  const persist = (next) => {
    hidden = next;
    saveHiddenProjects(storage, hidden);
    emit();
  };
  const build = () => ({
    projects,
    hidden,
    selected: projects.filter((key) => !hidden.includes(key)),
    // True when projects exist but all are switched off. An empty `selected` is ambiguous (it is also the state before
    // the project list has loaded), so consumers that build a server-side projects filter must check this flag and
    // skip the request instead of omitting the filter.
    noneSelected: projects.length > 0 && projects.every((key) => hidden.includes(key)),
    isSelected: (key) => !hidden.includes(key),
  });
  return {
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    getSnapshot: () => (snapshot ??= build()),
    setProjects(rows) {
      const next = projectKeysOf(rows);
      // Persisted selections may hold legacy Jira keys; translate them to the current project keys.
      const byJiraKey = new Map();
      if (Array.isArray(rows)) {
        rows.forEach((row) => {
          const jiraKey = row?.jiraProjectKey;
          if (typeof jiraKey === "string" && jiraKey !== "" && typeof row?.projectKey === "string" && row.projectKey !== "") {
            byJiraKey.set(jiraKey, row.projectKey);
          }
        });
      }
      const migrated = cleanKeys(hidden.map((key) => (next.includes(key) ? key : (byJiraKey.get(key) ?? key))));
      const hiddenChanged = migrated.join("\n") !== hidden.join("\n");
      if (!hiddenChanged && next.join("\n") === projects.join("\n")) return;
      projects = next;
      if (hiddenChanged) {
        hidden = migrated;
        saveHiddenProjects(storage, hidden);
      }
      emit();
    },
    toggle(key) {
      persist(hidden.includes(key) ? hidden.filter((k) => k !== key) : [...hidden, key]);
    },
    setSelected(keys) {
      const wanted = new Set(cleanKeys(keys));
      persist(projects.filter((key) => !wanted.has(key)));
    },
    selectAll: () => persist([]),
    deselectAll: () => persist([...projects]),
  };
}

// Agents shown for the current selection: an agent stays visible when it has no project link or when at least one of
// its projects (agent_projects, exposed as `agent.projects`) is selected.
export function filterAgentsByProjects(agents, isSelected) {
  if (!Array.isArray(agents)) return agents;
  return agents.filter((agent) => {
    const keys = Array.isArray(agent?.projects) ? agent.projects : [];
    return keys.length === 0 || keys.some((key) => isSelected(key));
  });
}
