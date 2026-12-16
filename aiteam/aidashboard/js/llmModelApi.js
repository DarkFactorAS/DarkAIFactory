import { apiFetch } from "./auth.jsx";

export const LLM_PROVIDERS = ["Claude", "Copilot"];
export const LLM_STATUSES = ["active", "inactive"];

// Like the shared request helper, but keeps the `agents` list of 409 responses on the error.
async function llmRequest(url, options) {
  const response = await apiFetch(url, { headers: { "Content-Type": "application/json" }, ...options });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    let agents = [];
    try {
      const body = await response.json();
      if (body.error) message = body.error;
      if (Array.isArray(body.agents)) agents = body.agents;
    } catch {
      // keep generic message
    }
    const error = new Error(message);
    error.status = response.status;
    error.agents = agents;
    throw error;
  }
  return response.status === 204 ? null : response.json();
}

export const listLlmModels = () => llmRequest("/api/llm-models");

export const createLlmModel = (model) =>
  llmRequest("/api/llm-models", { method: "POST", body: JSON.stringify(model) });

export const updateLlmModel = (id, model) =>
  llmRequest(`/api/llm-models/${id}`, { method: "PUT", body: JSON.stringify(model) });

export const deleteLlmModel = (id) => llmRequest(`/api/llm-models/${id}`, { method: "DELETE" });

export const setDefaultLlmModel = (id) => llmRequest(`/api/llm-models/${id}/default`, { method: "POST" });

export const listLlmProviders = () => llmRequest("/api/llm-providers");

export const setLlmProviderState = (provider, body) =>
  llmRequest(`/api/llm-providers/${encodeURIComponent(provider)}`, { method: "PUT", body: JSON.stringify(body) });

export const setLlmProviderPaused = (provider, paused) => setLlmProviderState(provider, { paused });

export const resumeLlmProviderAutoPause = (provider) =>
  llmRequest(`/api/llm-providers/${encodeURIComponent(provider)}/auto-resume`, { method: "POST" });
