import { useEffect, useRef, useState } from "react";
import {
  CAPABILITIES,
  CONTAINERS,
  PROVIDERS,
  createAgent,
  deleteAgent,
  listModels,
  listProjects,
  updateAgent,
} from "./agentApi.js";
import {
  MAX_POLL_INTERVAL_SECONDS,
  MIN_POLL_INTERVAL_SECONDS,
  POLL_INTERVAL_UNITS,
  pollIntervalToSeconds,
  secondsToPollInterval,
  validatePollInterval,
} from "./pollInterval.js";

function formatSeconds(seconds) {
  if (seconds % 3600 === 0) return `${seconds / 3600} h`;
  if (seconds % 60 === 0) return `${seconds / 60} min`;
  return `${seconds} s`;
}

const POLL_INTERVAL_HINT = `${formatSeconds(MIN_POLL_INTERVAL_SECONDS)} – ${formatSeconds(MAX_POLL_INTERVAL_SECONDS)}`;

// Create/edit form for an agent definition. `agent` is null in create mode.
export default function AgentEditor({ agent, onSaved, onCancel, onDeleted }) {
  const [name, setName] = useState(agent?.name ?? "");
  const [role, setRole] = useState(agent?.role ?? "");
  const [behavior, setBehavior] = useState(agent?.behavior ?? "");
  const [provider, setProvider] = useState(agent?.llmProvider ?? PROVIDERS[0]);
  const [model, setModel] = useState(agent?.llmModel ?? "");
  const [container, setContainer] = useState(agent?.container ?? "");
  const [enabled, setEnabled] = useState(agent?.enabled ?? false);
  const [poll, setPoll] = useState(() => secondsToPollInterval(agent?.pollIntervalSeconds));
  const [pollError, setPollError] = useState(null);
  const [capabilities, setCapabilities] = useState(
    () => new Set((agent?.capabilities ?? []).filter((c) => c.enabled).map((c) => c.capability)),
  );
  const [projects, setProjects] = useState(() => new Set(agent?.projects ?? []));
  const [allProjects, setAllProjects] = useState(agent?.allProjects ?? false);
  const [projectOptions, setProjectOptions] = useState([]);
  const [modelOptions, setModelOptions] = useState([]);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const [confirmingDelete, setConfirmingDelete] = useState(false);
  const inFlight = useRef(false);

  useEffect(() => {
    listProjects()
      .then(setProjectOptions)
      .catch((e) => setError(e.message));
    listModels(agent?.id)
      .then(setModelOptions)
      .catch((e) => setError(e.message));
  }, []);

  // "" is the Default option: the agent's llm_model is stored as NULL and follows the provider's default row.
  const providerModels = modelOptions.filter(
    (m) => String(m.llmProvider).toLowerCase() === provider.toLowerCase(),
  );
  const defaultModel = providerModels.find((m) => m.isDefault);
  const otherModels = providerModels.filter((m) => !m.isDefault);
  const selectedModel = defaultModel && model === defaultModel.model ? "" : model;
  const unlisted = selectedModel !== "" && !otherModels.some((m) => m.model === selectedModel);

  function changeProvider(value) {
    setProvider(value);
    setModel("");
  }

  function toggle(set, setSet, value) {
    const next = new Set(set);
    if (next.has(value)) next.delete(value);
    else next.add(value);
    setSet(next);
  }

  async function handleSubmit(event) {
    event.preventDefault();
    if (inFlight.current) return;
    const pollValidation = validatePollInterval(poll.value, poll.unit);
    if (pollValidation) {
      setPollError(pollValidation);
      return;
    }
    setPollError(null);
    inFlight.current = true;
    setSaving(true);
    setError(null);
    const body = {
      name,
      role,
      behavior,
      llmProvider: provider,
      llmModel: selectedModel || null,
      container: container || null,
      pollIntervalSeconds: pollIntervalToSeconds(poll.value, poll.unit),
      enabled,
      capabilities: CAPABILITIES.map((c) => ({ capability: c, enabled: capabilities.has(c) })),
      allProjects,
      projects: allProjects ? [] : [...projects],
    };
    try {
      if (agent) {
        await updateAgent(agent.id, body);
      } else {
        await createAgent(body);
      }
      onSaved();
    } catch (e) {
      setError(e.message);
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  }

  async function handleDelete() {
    if (inFlight.current || !agent) return;
    inFlight.current = true;
    setSaving(true);
    setError(null);
    try {
      await deleteAgent(agent.id);
      onDeleted();
    } catch (e) {
      setError(e.message);
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  }

  const label = "block text-sm font-medium";
  const field = "w-full rounded border border-slate-300 dark:border-slate-600 p-1 text-sm";
  return (
    <form
      onSubmit={handleSubmit}
      aria-label={agent ? `Edit ${agent.name}` : "Create agent"}
      className="space-y-2"
    >
      <label className={label}>
        Name
        <input className={field} value={name} maxLength={255} required onChange={(e) => setName(e.target.value)} />
      </label>
      <label className={label}>
        Role
        <input className={field} value={role} required onChange={(e) => setRole(e.target.value)} />
      </label>
      <label className={label}>
        Behavior
        <textarea
          className={field}
          rows={5}
          maxLength={8000}
          value={behavior}
          required
          onChange={(e) => setBehavior(e.target.value)}
        />
      </label>
      <div className="flex gap-2">
        <label className={label}>
          Provider
          <select className={field} value={provider} onChange={(e) => changeProvider(e.target.value)}>
            {PROVIDERS.map((p) => (
              <option key={p}>{p}</option>
            ))}
          </select>
        </label>
        <label className={`${label} grow`}>
          Model
          <select className={field} value={selectedModel} onChange={(e) => setModel(e.target.value)}>
            <option value="">{defaultModel?.name ?? "Default"}</option>
            {otherModels.map((m) => (
              <option key={m.model} value={m.model}>
                {m.name}
              </option>
            ))}
            {unlisted && <option value={selectedModel}>{selectedModel} (not in list)</option>}
          </select>
        </label>
      </div>
      <label className={label}>
        Container
        <select className={field} value={container} onChange={(e) => setContainer(e.target.value)}>
          <option value="">(none)</option>
          {CONTAINERS.map((c) => (
            <option key={c}>{c}</option>
          ))}
        </select>
      </label>
      <div>
        <label className={label}>
          Poll interval
          <div className="flex gap-2">
            <input
              type="number"
              min={0}
              step="any"
              className={field}
              value={poll.value}
              aria-invalid={pollError ? true : undefined}
              onChange={(e) => {
                setPoll({ ...poll, value: e.target.value });
                setPollError(null);
              }}
            />
            <select
              className={field}
              aria-label="Poll interval unit"
              value={poll.unit}
              onChange={(e) => {
                setPoll({ ...poll, unit: e.target.value });
                setPollError(null);
              }}
            >
              {POLL_INTERVAL_UNITS.map((u) => (
                <option key={u.key} value={u.key}>
                  {u.label}
                </option>
              ))}
            </select>
          </div>
        </label>
        <p className="text-xs text-slate-500 dark:text-slate-400">{POLL_INTERVAL_HINT}</p>
        {pollError && (
          <p role="alert" className="text-sm text-red-600 dark:text-red-400">
            {pollError}
          </p>
        )}
      </div>
      <label className="flex items-center gap-1 text-sm font-medium">
        <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
        Enabled
      </label>
      <fieldset>
        <legend className={label}>Capabilities</legend>
        <div className="flex flex-wrap gap-3 text-sm">
          {CAPABILITIES.map((c) => (
            <label key={c} className="flex items-center gap-1">
              <input
                type="checkbox"
                checked={capabilities.has(c)}
                onChange={() => toggle(capabilities, setCapabilities, c)}
              />
              {c}
            </label>
          ))}
        </div>
      </fieldset>
      <fieldset>
        <legend className={label}>Projects</legend>
        <div className="flex flex-wrap gap-3 text-sm">
          <label className="flex items-center gap-1">
            <input type="checkbox" checked={allProjects} onChange={(e) => setAllProjects(e.target.checked)} />
            All projects
          </label>
          {projectOptions.map((key) => (
            <label key={key} className="flex items-center gap-1">
              <input
                type="checkbox"
                checked={allProjects || projects.has(key)}
                disabled={allProjects}
                onChange={() => toggle(projects, setProjects, key)}
              />
              {key}
            </label>
          ))}
          {projectOptions.length === 0 && <span className="text-slate-500 dark:text-slate-400">No projects available.</span>}
        </div>
      </fieldset>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex gap-2">
        <button
          type="submit"
          disabled={saving}
          className="rounded bg-slate-900 px-3 py-1 text-sm text-white disabled:opacity-50"
        >
          Save
        </button>
        <button type="button" onClick={onCancel} className="rounded border px-3 py-1 text-sm">
          Cancel
        </button>
        {agent && (
          <button
            type="button"
            disabled={saving}
            onClick={() => setConfirmingDelete(true)}
            className="rounded border px-3 py-1 text-sm text-red-700 dark:text-red-400 disabled:opacity-50"
          >
            Delete
          </button>
        )}
      </div>
      {agent && confirmingDelete && (
        <div role="alertdialog" aria-label={`Delete ${agent.name}`} className="mt-2 rounded bg-red-50 dark:bg-red-950 p-2 text-xs">
          <p>Delete {agent.name}?</p>
          <div className="mt-1 flex gap-2">
            <button
              type="button"
              disabled={saving}
              onClick={handleDelete}
              className="rounded bg-red-700 px-2 py-0.5 text-white disabled:opacity-50"
            >
              Confirm
            </button>
            <button type="button" onClick={() => setConfirmingDelete(false)} className="rounded border px-2 py-0.5">
              Cancel
            </button>
          </div>
        </div>
      )}
    </form>
  );
}
