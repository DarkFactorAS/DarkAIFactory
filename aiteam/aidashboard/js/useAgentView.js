import { useCallback, useState } from "react";
import { normalizeAgentView, readStoredAgentView, storeAgentView } from "./agentView.js";

// Browser-only preference: how much each agent card shows (localStorage, default "small").
export default function useAgentView() {
  const [agentView, setView] = useState(readStoredAgentView);
  const setAgentView = useCallback((value) => {
    const next = normalizeAgentView(value);
    storeAgentView(next);
    setView(next);
  }, []);
  return { agentView, setAgentView };
}
