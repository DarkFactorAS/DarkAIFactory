// Modes of the New task bar. "task" creates an AI task (POST /api/agent-tasks). "sparring" is a placeholder for a
// later feature: it can be selected but does not create anything yet.
export const TASK_MODE = "task";
export const SPARRING_MODE = "sparring";

export const NEW_TASK_MODES = [
  { value: TASK_MODE, label: "Task" },
  { value: SPARRING_MODE, label: "Sparring" },
];

export const DEFAULT_NEW_TASK_MODE = TASK_MODE;

/** True when submitting in this mode creates an AI task. Unknown modes create nothing. */
export function modeCreatesTask(mode) {
  return mode === TASK_MODE;
}
