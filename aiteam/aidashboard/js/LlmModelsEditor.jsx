import { useCallback, useEffect, useState } from "react";
import {
  LLM_PROVIDERS,
  LLM_STATUSES,
  createLlmModel,
  deleteLlmModel,
  listLlmModels,
  listLlmProviders,
  setDefaultLlmModel,
  setLlmProviderState,
  updateLlmModel,
} from "./llmModelApi.js";

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";
const primaryClass =
  "rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-xs font-semibold text-white disabled:opacity-50";

const STATUS_BADGE = {
  active: "bg-emerald-100 text-emerald-800 dark:bg-emerald-900 dark:text-emerald-200",
  inactive: "bg-slate-200 text-slate-700 dark:bg-slate-700 dark:text-slate-200",
};

// Client-side check matching the server rules. Returns an error message or null.
export function validateLlmModel({ provider, name, model, sortOrder }) {
  if (!LLM_PROVIDERS.includes(provider)) return "The provider must be Claude or Copilot.";
  if (!name.trim() || name.trim().length > 255) return "The name is required (max 255 characters).";
  // An empty model is valid for Copilot: it means the CLI chooses its own default.
  const modelText = (model ?? "").trim();
  if (modelText.length > 255) return "The model must be at most 255 characters.";
  if (!modelText && provider !== "Copilot") return "The model is required (max 255 characters).";
  const order = Number(sortOrder);
  if (sortOrder === "" || !Number.isInteger(order) || order < 0) return "The sort order must be a whole number, 0 or more.";
  return null;
}

function AgentList({ agents }) {
  if (!agents?.length) return null;
  return (
    <ul data-testid="llm-error-agents" className="ml-4 list-disc">
      {agents.map((agent) => (
        <li key={agent.id}>{agent.name}</li>
      ))}
    </ul>
  );
}

function ModelForm({ initial, submitLabel, onSubmit, onCancel }) {
  const [draft, setDraft] = useState({
    provider: initial.provider,
    name: initial.name,
    model: initial.model,
    status: initial.status,
    sortOrder: String(initial.sortOrder),
  });
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  // The server rejects provider/model changes on a default model, so don't let them be edited.
  const lockIdentity = Boolean(initial.isDefault);
  const set = (key) => (event) => setDraft({ ...draft, [key]: event.target.value });

  const submit = async (event) => {
    event.preventDefault();
    const problem = validateLlmModel(draft);
    if (problem) {
      setError({ message: problem });
      return;
    }
    setSaving(true);
    setError(null);
    try {
      await onSubmit({
        provider: draft.provider,
        name: draft.name.trim(),
        model: draft.model.trim(),
        status: draft.status,
        sortOrder: Number(draft.sortOrder),
      });
    } catch (err) {
      setError({ message: err.message, agents: err.agents });
      setSaving(false);
    }
  };

  return (
    <form onSubmit={submit} data-testid="llm-form" className="mb-4 flex flex-col gap-2 rounded border border-slate-300 dark:border-slate-600 p-3">
      <label className="text-xs">
        Provider
        <select aria-label="Provider" className={inputClass} value={draft.provider} onChange={set("provider")} disabled={lockIdentity} title={lockIdentity ? "The provider and model of a default model cannot be changed." : undefined}>
          {LLM_PROVIDERS.map((p) => (
            <option key={p} value={p}>{p}</option>
          ))}
        </select>
      </label>
      <label className="text-xs">
        Name
        <input aria-label="Name" className={inputClass} value={draft.name} onChange={set("name")} />
      </label>
      <label className="text-xs">
        Model
        <input aria-label="Model" className={inputClass} value={draft.model} onChange={set("model")} disabled={lockIdentity} title={lockIdentity ? "The provider and model of a default model cannot be changed." : undefined} />
      </label>
      <label className="text-xs">
        Status
        <select aria-label="Status" className={inputClass} value={draft.status} onChange={set("status")}>
          {LLM_STATUSES.map((s) => (
            <option key={s} value={s}>{s}</option>
          ))}
        </select>
      </label>
      <label className="text-xs">
        Sort order
        <input aria-label="Sort order" className={inputClass} value={draft.sortOrder} onChange={set("sortOrder")} />
      </label>
      {error && (
        <div role="alert" data-testid="llm-form-error" className="text-xs text-red-600">
          {error.message}
          <AgentList agents={error.agents} />
        </div>
      )}
      <div className="flex gap-2">
        <button type="submit" className={primaryClass} disabled={saving}>{submitLabel}</button>
        <button type="button" className={buttonClass} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  );
}

export default function LlmModelsEditor() {
  const [models, setModels] = useState([]);
  const [loadError, setLoadError] = useState(null);
  const [actionError, setActionError] = useState(null);
  const [form, setForm] = useState(null); // { mode: "add" } | { mode: "edit", item }
  const [confirmDelete, setConfirmDelete] = useState(null);
  const [busy, setBusy] = useState(false);
  const [stateByProvider, setStateByProvider] = useState({});

  const reload = useCallback(async () => {
    try {
      const [loaded, providers] = await Promise.all([listLlmModels(), listLlmProviders()]);
      setModels(loaded);
      setStateByProvider(Object.fromEntries((providers ?? []).map((p) => [p.provider, { paused: Boolean(p.paused), disabled: Boolean(p.disabled) }])));
      setLoadError(null);
    } catch (err) {
      setLoadError(err.message);
    }
  }, []);

  useEffect(() => {
    reload();
  }, [reload]);

  const run = async (action) => {
    setBusy(true);
    setActionError(null);
    try {
      await action();
      await reload();
      return true;
    } catch (err) {
      setActionError({ message: err.message, agents: err.agents });
      return false;
    } finally {
      setBusy(false);
    }
  };

  const save = async (write) => {
    if (form.mode === "edit") await updateLlmModel(form.item.id, write);
    else await createLlmModel(write);
    setForm(null);
    await reload();
  };

  const nextSortOrder = models.reduce((max, m) => Math.max(max, m.sortOrder), 0) + 10;

  return (
    <section data-testid="llm-models-editor" className="max-w-5xl">
      <div className="mb-3 flex items-center gap-3">
        <h2 className="text-lg font-semibold">LLM Models</h2>
        <button
          type="button"
          className={primaryClass}
          onClick={() => setForm({ mode: "add" })}
        >
          Add model
        </button>
      </div>
      <div data-testid="llm-providers" className="mb-4 rounded border border-slate-300 dark:border-slate-600 p-3">
        <h3 className="mb-2 text-sm font-semibold">Providers</h3>
        <div className="flex flex-col gap-2">
          {LLM_PROVIDERS.map((provider) => {
            const loaded = provider in stateByProvider;
            const { paused, disabled } = stateByProvider[provider] ?? { paused: false, disabled: false };
            const current = disabled ? "Disabled" : paused ? "Paused" : "Active";
            const options = [
              ["Active", { paused: false, disabled: false }],
              ["Paused", { paused: true, disabled: false }],
              // Agents only honour `paused` (AgentRepository/AgentLoop), so Disabled must also pause
              // the provider until the agent provider-state check reads the disabled flag.
              ["Disabled", { paused: true, disabled: true }],
            ];
            // Ignore activation while a request is in flight; buttons stay focusable (aria-disabled)
            // so keyboard focus is not lost when an arrow key triggers a state change.
            const select = (body) => !busy && run(async () => {
              const updated = await setLlmProviderState(provider, body);
              setStateByProvider((cur) => ({
                ...cur,
                [provider]: { paused: Boolean(updated.paused), disabled: Boolean(updated.disabled) },
              }));
            });
            return (
              <div key={provider} data-testid={`llm-provider-${provider}`} className="flex items-center gap-3 text-sm">
                <span>{provider}</span>
                <div
                  role="radiogroup"
                  aria-label={`${provider} state`}
                  className="inline-flex gap-1"
                  onKeyDown={(e) => {
                    const idx = options.findIndex(([label]) => label === e.target.dataset?.option);
                    if (idx < 0) return;
                    const last = options.length - 1;
                    const next = {
                      ArrowRight: idx === last ? 0 : idx + 1,
                      ArrowDown: idx === last ? 0 : idx + 1,
                      ArrowLeft: idx === 0 ? last : idx - 1,
                      ArrowUp: idx === 0 ? last : idx - 1,
                      Home: 0,
                      End: last,
                    }[e.key];
                    if (next === undefined) return;
                    e.preventDefault();
                    e.currentTarget.querySelectorAll('[role="radio"]')[next]?.focus();
                    if (options[next][0] !== current) select(options[next][1]);
                  }}
                >
                  {options.map(([label, body]) => (
                    <button
                      key={label}
                      type="button"
                      role="radio"
                      data-option={label}
                      aria-checked={current === label}
                      tabIndex={current === label ? 0 : -1}
                      className={`${buttonClass}${current === label ? " font-bold ring-2 ring-slate-500" : ""}`}
                      disabled={!loaded}
                      aria-disabled={busy || undefined}
                      onClick={() => select(body)}
                    >
                      {label}
                    </button>
                  ))}
                </div>
                {paused && !disabled && (
                  <span
                    data-testid={`llm-provider-paused-${provider}`}
                    role="status"
                    className="rounded bg-amber-500 px-2 py-0.5 text-xs font-bold uppercase text-white"
                  >
                    {provider} paused
                  </span>
                )}
                {disabled && (
                  <span
                    data-testid={`llm-provider-disabled-${provider}`}
                    role="status"
                    className="rounded bg-slate-500 px-2 py-0.5 text-xs font-bold uppercase text-white"
                  >
                    {provider} disabled
                  </span>
                )}
              </div>
            );
          })}
        </div>
      </div>
      {loadError && <p role="alert" className="mb-2 text-sm text-red-600">{loadError}</p>}
      {actionError && (
        <div role="alert" data-testid="llm-error" className="mb-2 text-sm text-red-600">
          {actionError.message}
          <AgentList agents={actionError.agents} />
        </div>
      )}
      {form && (
        <ModelForm
          key={form.mode === "edit" ? form.item.id : "add"}
          initial={
            form.mode === "edit"
              ? form.item
              : { provider: LLM_PROVIDERS[0], name: "", model: "", status: "active", sortOrder: nextSortOrder }
          }
          submitLabel={form.mode === "edit" ? "Save" : "Create"}
          onSubmit={save}
          onCancel={() => setForm(null)}
        />
      )}
      {LLM_PROVIDERS.map((provider) => {
        const rows = models.filter((m) => m.provider === provider);
        return (
          <div key={provider} data-testid={`llm-group-${provider}`} className="mb-6">
            <h3 className="mb-1 text-sm font-semibold">{provider}</h3>
            <table className="w-full text-left text-sm">
              <thead>
                <tr className="border-b border-slate-300 dark:border-slate-600">
                  <th className="p-1">Name</th>
                  <th className="p-1">Model</th>
                  <th className="p-1">Status</th>
                  <th className="p-1">Default</th>
                  <th className="p-1">Sort order</th>
                  <th className="p-1">Agents using</th>
                  <th className="p-1">Actions</th>
                </tr>
              </thead>
              <tbody>
                {rows.length === 0 && (
                  <tr><td colSpan={7} className="p-1 text-xs text-slate-500">No models.</td></tr>
                )}
                {rows.map((item) => {
                  const count = item.agentCount ?? item.agents?.length ?? 0;
                  const flagged = count > 0 && item.status !== "active";
                  return (
                    <tr key={item.id} data-testid="llm-row" className="border-b border-slate-200 dark:border-slate-700">
                      <td className="p-1">{item.name}</td>
                      <td className="p-1 font-mono text-xs">{item.model}</td>
                      <td className="p-1">
                        <span className={`rounded px-2 py-0.5 text-xs ${STATUS_BADGE[item.status] ?? ""}`}>{item.status}</span>
                      </td>
                      <td className="p-1">{item.isDefault ? <span title="Default model">★ Default</span> : ""}</td>
                      <td className="p-1">{item.sortOrder}</td>
                      <td className="p-1">
                        <span title={(item.agents ?? []).map((a) => a.name).join(", ")}>{count}</span>
                        {flagged && (
                          <span
                            data-testid="llm-inuse-flag"
                            className="ml-1 text-xs text-amber-600"
                            title={`Used by ${count} agent(s) while ${item.status}`}
                          >
                            ⚠ in use while {item.status}
                          </span>
                        )}
                      </td>
                      <td className="flex flex-wrap gap-1 p-1">
                        <button type="button" className={buttonClass} disabled={busy} onClick={() => setForm({ mode: "edit", item })}>
                          Edit
                        </button>
                        {!item.isDefault && item.status === "active" && (
                          <button type="button" className={buttonClass} disabled={busy} onClick={() => run(() => setDefaultLlmModel(item.id))}>
                            Set as default
                          </button>
                        )}
                        {!item.isDefault && (
                          <button type="button" className={buttonClass} disabled={busy} onClick={() => setConfirmDelete(item)}>
                            Delete
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        );
      })}
      {confirmDelete && (
        <div role="dialog" data-testid="llm-delete-dialog" className="rounded border border-red-300 p-3 text-sm">
          <p>Delete model "{confirmDelete.name}"?</p>
          <div className="mt-2 flex gap-2">
            <button
              type="button"
              className={primaryClass}
              data-testid="llm-delete-confirm"
              disabled={busy}
              onClick={async () => {
                const target = confirmDelete;
                setConfirmDelete(null);
                await run(() => deleteLlmModel(target.id));
              }}
            >
              Confirm delete
            </button>
            <button type="button" className={buttonClass} onClick={() => setConfirmDelete(null)}>Cancel</button>
          </div>
        </div>
      )}
    </section>
  );
}
