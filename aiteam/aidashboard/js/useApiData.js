import { useCallback, useEffect, useState } from "react";
import { apiFetch } from "./auth.jsx";

// Fetches JSON from the API and exposes loading/error state.
// With options.pollMs the data is re-fetched at that interval; background
// refreshes keep the existing data, and a failed poll keeps the last good data.
export default function useApiData(url, { pollMs } = {}) {
  const [state, setState] = useState({ data: null, total: null, loading: true, error: null });
  const [version, setVersion] = useState(0);
  const reload = useCallback(() => setVersion((v) => v + 1), []);

  useEffect(() => {
    const controller = new AbortController();
    let cancelled = false;
    let inFlight = false;

    const load = (initial) => {
      // Skip a poll tick while the previous request is still running, so slow
      // responses can complete instead of being aborted by the next tick.
      if (inFlight) return;
      inFlight = true;
      let total = null;
      apiFetch(url, { signal: controller.signal })
        .then((response) => {
          if (!response.ok) {
            throw new Error(`Request failed (${response.status})`);
          }
          // Optional total of all matching items when the list itself is capped (X-Total-Count header).
          const header = Number.parseInt(response.headers?.get?.("X-Total-Count") ?? "", 10);
          total = Number.isFinite(header) ? header : null;
          return response.json();
        })
        .then((data) => {
          if (!cancelled) setState({ data, total, loading: false, error: null });
        })
        .catch((error) => {
          if (cancelled || error.name === "AbortError") return;
          setState((prev) => ({ data: initial ? null : prev.data, total: initial ? null : prev.total, loading: false, error: error.message }));
        })
        .finally(() => {
          inFlight = false;
        });
    };

    setState({ data: null, total: null, loading: true, error: null });
    load(true);
    const timer = pollMs ? setInterval(() => load(false), pollMs) : null;

    return () => {
      cancelled = true;
      if (timer) clearInterval(timer);
      controller.abort();
    };
  }, [url, pollMs, version]);

  return { ...state, reload };
}
