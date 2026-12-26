import { useCallback, useState } from "react";
import { loadLayout, normalizeLayout, resetLayout, saveLayout } from "./widgetLayout.js";

// Browser-only preference: widget order per column (localStorage).
export default function useWidgetLayout() {
  const [layout, setLayoutState] = useState(loadLayout);
  const setLayout = useCallback((next) => {
    const normalized = normalizeLayout(next);
    setLayoutState(normalized);
    saveLayout(normalized);
  }, []);
  const reset = useCallback(() => {
    setLayoutState(resetLayout());
  }, []);
  return { layout, setLayout, reset };
}
