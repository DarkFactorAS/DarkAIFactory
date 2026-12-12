import { useCallback, useState } from "react";
import { readStoredAutoHide, storeAutoHide } from "./autoHideAgents.js";

// Browser-only preference: hide agent cards that are not active (localStorage, default off).
export default function useAutoHideAgents() {
  const [autoHide, setAutoHide] = useState(readStoredAutoHide);
  const toggleAutoHide = useCallback(() => {
    setAutoHide((prev) => {
      storeAutoHide(!prev);
      return !prev;
    });
  }, []);
  return { autoHide, toggleAutoHide };
}
