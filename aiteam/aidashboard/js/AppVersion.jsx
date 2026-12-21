import { useEffect, useState } from "react";
import { apiFetch } from "./auth.jsx";

export function AppVersion() {
  const [version, setVersion] = useState(null);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      try {
        const response = await apiFetch("/api/version");
        if (!response || !response.ok) return;
        const body = await response.json();
        const value = body?.version;
        if (!cancelled && typeof value === "string" && value) setVersion(value);
      } catch {
        // Version display is optional; ignore failures.
      }
    })();
    return () => {
      cancelled = true;
    };
  }, []);

  if (!version) return null;
  return (
    <span data-testid="app-version" className="text-xs text-slate-400 dark:text-slate-500">
      {version === "dev" ? "dev" : `v${version}`}
    </span>
  );
}

export default AppVersion;
