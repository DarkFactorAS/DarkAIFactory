// Modes of the New task bar. "task" creates an AI task that Planning triages. "sparring" creates a sparring task:
// the agent with the Planning capability discusses the technical solution until it has no more questions, a person
// approves the plan in the task dialog and the agent creates the sub-tasks.
export const TASK_MODE = "task";
export const SPARRING_MODE = "sparring";

export const NEW_TASK_MODES = [
  { value: TASK_MODE, label: "Task", submitLabel: "Create task", placeholder: "What should the AI team do?" },
  {
    value: SPARRING_MODE,
    label: "Sparring",
    submitLabel: "Start sparring",
    placeholder: "Which technical solution do you want to discuss with the Tech lead?",
  },
];

export const DEFAULT_NEW_TASK_MODE = SPARRING_MODE;

/** The dropdown entry of a mode; unknown modes fall back to Task. */
export function newTaskMode(mode) {
  return NEW_TASK_MODES.find((m) => m.value === mode) ?? NEW_TASK_MODES[0];
}

/** Request body of POST /api/agent-tasks. */
export function newTaskBody(mode, projectKey, title, description) {
  return { projectKey, title, description, mode: newTaskMode(mode).value };
}
