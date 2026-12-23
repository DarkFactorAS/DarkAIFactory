import { apiFetch } from "./auth.jsx";

async function usageRequest(url, options) {
  const response = await apiFetch(url, options);
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      // Endpoints return either { error } or ASP.NET ProblemDetails ({ detail }).
      if (body?.error) message = body.error;
      else if (body?.detail) message = body.detail;
    } catch {
      // keep generic message
    }
    throw new Error(message);
  }
  return response.json();
}

// Starts a fresh measurement: Copilot live, plus a Claude probe (returned as claudeProbe { id, status }).
export const measureUsage = () => usageRequest("/api/usage/measure", { method: "POST" });

// Status of a Claude probe: pending, running, done, busy or failed (with error).
export const getUsageProbe = (id) => usageRequest(`/api/usage/measure/${encodeURIComponent(id)}`);
