import { useCallback, useState } from "react";
import { VIEW_SECTIONS, defaultViewSettings, readStoredViewSettings, storeViewSettings } from "./viewSettings.js";

// Browser-only preference: which dashboard sections are visible (localStorage).
export default function useViewSettings() {
  const [visibility, setVisibility] = useState(readStoredViewSettings);
  const toggle = useCallback((id) => {
    if (!VIEW_SECTIONS.some((s) => s.id === id)) return;
    setVisibility((prev) => {
      const next = { ...prev, [id]: !prev[id] };
      storeViewSettings(next);
      return next;
    });
  }, []);
  const showAll = useCallback(() => {
    const next = defaultViewSettings();
    storeViewSettings(next);
    setVisibility(next);
  }, []);
  return { visibility, toggle, showAll };
}
