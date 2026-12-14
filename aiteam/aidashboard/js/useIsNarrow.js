import { useEffect, useState } from "react";

export const NARROW_QUERY = "(max-width: 1279px)";

function createQuery() {
  if (typeof window === "undefined" || typeof window.matchMedia !== "function") return null;
  return window.matchMedia(NARROW_QUERY);
}

// True when the viewport is narrower than 1280px; updates on resize. False when matchMedia is unavailable.
export default function useIsNarrow() {
  const [isNarrow, setIsNarrow] = useState(() => createQuery()?.matches ?? false);

  useEffect(() => {
    const mql = createQuery();
    if (!mql) return undefined;
    const onChange = (event) => setIsNarrow(event.matches);
    setIsNarrow(mql.matches);
    mql.addEventListener("change", onChange);
    return () => mql.removeEventListener("change", onChange);
  }, []);

  return isNarrow;
}
