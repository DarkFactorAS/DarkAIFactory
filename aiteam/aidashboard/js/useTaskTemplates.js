import { useCallback, useEffect, useState } from "react";
import { TASK_TEMPLATES_CHANGED_EVENT, getTaskTemplates } from "./agentApi.js";
import { apiFetch } from "./auth.jsx";
import { newTaskBody } from "./newTaskMode.js";

// POST /api/agent-tasks; resolves with the created task DTO.
async function postAgentTask(body) {
  const response = await apiFetch("/api/agent-tasks", {
    headers: { "Content-Type": "application/json" },
    method: "POST",
    body: JSON.stringify(body),
  });
  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const data = await response.json();
      if (data.error) message = data.error;
    } catch {
      // keep generic message
    }
    throw new Error(message);
  }
  return response.json();
}

// Loads the task templates (reloading when they change) and creates tasks from them.
// Callers own any busy/status state.
export function useTaskTemplates() {
  const [templates, setTemplates] = useState([]);

  const loadTemplates = useCallback(() => {
    getTaskTemplates()
      .then((data) => setTemplates(Array.isArray(data) ? data : []))
      .catch(() => setTemplates([]));
  }, []);

  useEffect(() => {
    loadTemplates();
    window.addEventListener(TASK_TEMPLATES_CHANGED_EVENT, loadTemplates);
    return () => window.removeEventListener(TASK_TEMPLATES_CHANGED_EVENT, loadTemplates);
  }, [loadTemplates]);

  const createFromTemplate = useCallback(
    (template, projectKey) =>
      postAgentTask(newTaskBody(template.mode, projectKey, template.name, template.description)),
    [],
  );

  return { templates, createFromTemplate };
}
