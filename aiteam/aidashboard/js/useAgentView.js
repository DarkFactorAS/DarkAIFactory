import { useCallback, useState } from "react";
import { AGENT_VIEWS, AGENT_VIEW_STORAGE_KEY, DEFAULT_AGENT_VIEW, normalizeAgentView, storeAgentView } from "./agentView.js";
import useIsNarrow from "./useIsNarrow.js";

function readExplicitView() {
  try {
    const raw = window.localStorage.getItem(AGENT_VIEW_STORAGE_KEY);
    return raw === null ? null : normalizeAgentView(raw);
  } catch {
    return null;
  }
}

// Browser-only preference: how much each agent card shows (localStorage).
// Without an explicit choice the default is "small", or "none" on a narrow viewport.
// The default is never written to localStorage; only setAgentView stores a value.
export default function useAgentView() {
  const [explicitView, setExplicitView] = useState(readExplicitView);
  const isNarrow = useIsNarrow();
  const setAgentView = useCallback((value) => {
    const next = normalizeAgentView(value);
    storeAgentView(next);
    setExplicitView(next);
  }, []);
  const defaultView = isNarrow && AGENT_VIEWS.includes("none") ? "none" : DEFAULT_AGENT_VIEW;
  return { agentView: explicitView ?? defaultView, setAgentView };
}
