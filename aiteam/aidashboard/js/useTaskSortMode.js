import { useCallback, useState } from "react";
import { normalizeTaskSortMode, readStoredTaskSortMode, storeTaskSortMode } from "./taskSortMode.js";

// Browser-only preference: how the AI task list is sorted (localStorage, default "id").
export default function useTaskSortMode() {
  const [mode, setModeState] = useState(readStoredTaskSortMode);
  const setMode = useCallback((value) => {
    const next = normalizeTaskSortMode(value);
    storeTaskSortMode(next);
    setModeState(next);
  }, []);
  return { mode, setMode };
}
