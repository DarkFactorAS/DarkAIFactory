import { createContext, useContext, useEffect, useMemo, useSyncExternalStore } from "react";
import { PROJECTS_CHANGED_EVENT, getProjects } from "./agentApi.js";
import { createProjectSelectionStore } from "./projectSelectionStore.js";

const browserStorage = () => {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
};

const ProjectSelectionContext = createContext(null);

// Shared project filter: the available projects (from the anonymous /api/settings/projects, so it also works when
// logged out) and which of them are selected. The selection is persisted in localStorage.
export function ProjectSelectionProvider({ children, store: injected }) {
  const store = useMemo(() => injected ?? createProjectSelectionStore(browserStorage()), [injected]);
  const state = useSyncExternalStore(store.subscribe, store.getSnapshot);

  useEffect(() => {
    let cancelled = false;
    const load = () =>
      getProjects()
        .then((rows) => !cancelled && store.setProjects(rows))
        .catch(() => {
          // keep the last known project list
        });
    load();
    window.addEventListener(PROJECTS_CHANGED_EVENT, load);
    return () => {
      cancelled = true;
      window.removeEventListener(PROJECTS_CHANGED_EVENT, load);
    };
  }, [store]);

  const value = useMemo(
    () => ({
      projects: state.projects,
      selected: state.selected,
      isSelected: state.isSelected,
      toggle: store.toggle,
      setSelected: store.setSelected,
      selectAll: store.selectAll,
      deselectAll: store.deselectAll,
    }),
    [state, store]
  );
  return <ProjectSelectionContext.Provider value={value}>{children}</ProjectSelectionContext.Provider>;
}

export function useProjectSelection() {
  const value = useContext(ProjectSelectionContext);
  if (!value) throw new Error("useProjectSelection must be used inside ProjectSelectionProvider");
  return value;
}
