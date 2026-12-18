import { apiFetch } from "./auth.jsx";

async function logRequest(url) {
  const response = await apiFetch(url);
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const body = await response.json();
      if (body.error) message = body.error;
    } catch {
      // keep generic message
    }
    throw new Error(message);
  }
  return response.json();
}

export function buildLogQuery(filters = {}) {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(filters)) {
    if (value === undefined || value === null) continue;
    const text = String(value);
    if (text.trim() === "") continue;
    params.set(key, text);
  }
  return params.toString();
}

export function listLogs({ page, pageSize, id, loglevel, groupname, message, createdFrom, createdTo } = {}) {
  const query = buildLogQuery({ page, pageSize, id, loglevel, groupname, message, createdFrom, createdTo });
  return logRequest(query ? `/api/logs?${query}` : "/api/logs");
}

export const listLogLevels = () => logRequest("/api/logs/levels");
