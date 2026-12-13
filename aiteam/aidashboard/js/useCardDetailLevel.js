import { useCallback, useState } from "react";
import { normalizeDetailLevel, readStoredDetailLevel, storeDetailLevel } from "./cardDetailLevel.js";

// Browser-only preference: how much the AI task cards show (localStorage, default Full).
export default function useCardDetailLevel() {
  const [level, setLevelState] = useState(readStoredDetailLevel);
  const setLevel = useCallback((value) => {
    const next = normalizeDetailLevel(value);
    storeDetailLevel(next);
    setLevelState(next);
  }, []);
  return { level, setLevel };
}
