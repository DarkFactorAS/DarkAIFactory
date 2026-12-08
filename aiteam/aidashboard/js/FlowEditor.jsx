import { useCallback, useEffect, useState } from "react";
import { useAuth } from "./auth.jsx";
import { deleteFlag, deleteFlowStep, listFlags, listFlowSteps, saveFlag, saveFlowStep } from "./agentApi.js";

const CATEGORIES = ["ToDo", "InProgress", "Done"];
const AUTO_WHEN = ["", "BlockersDone", "PullRequestsMerged"];
const STEP_KEY_PATTERN = /^[A-Za-z][A-Za-z0-9_]{0,63}$/;
const FLAG_KEY_PATTERN = /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/;

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";
const primaryClass =
  "rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-xs font-semibold text-white disabled:opacity-50";

const emptyStep = { key: "", name: "", description: "", category: "ToDo", jiraStatus: "", autoAdvanceTo: "", autoAdvanceWhen: "" };
const emptyFlag = { key: "", name: "", description: "" };

function toStepRequest(step) {
  return {
    name: step.name.trim(),
    description: step.description ?? "",
    sortOrder: step.sortOrder ?? null,
    category: step.category,
    isInitial: step.isInitial ?? null,
    jiraStatus: step.jiraStatus || null,
    autoAdvanceTo: step.autoAdvanceWhen ? step.autoAdvanceTo || null : null,
    autoAdvanceWhen: step.autoAdvanceTo ? step.autoAdvanceWhen || null : null,
  };
}

function StepRow({ step, steps, canEdit, onSaved, onError }) {
  const [draft, setDraft] = useState(null);
  const [busy, setBusy] = useState(false);
  const run = async (action) => {
    setBusy(true);
    onError(null);
    try {
      await action();
      setDraft(null);
      onSaved();
    } catch (err) {
      onError(err.message);
    } finally {
      setBusy(false);
    }
  };
  const move = (delta) => {
    const index = steps.findIndex((s) => s.key === step.key);
    const other = steps[index + delta];
    if (!other) return;
    run(async () => {
      await saveFlowStep(step.key, toStepRequest({ ...step, sortOrder: other.sortOrder }));
      await saveFlowStep(other.key, toStepRequest({ ...other, sortOrder: step.sortOrder }));
    });
  };

  if (draft) {
    return (
      <tr data-testid={`flow-step-${step.key}`}>
        <td className="p-1 font-mono text-xs">{step.key}</td>
        <td className="p-1">
          <input aria-label="Step name" className={inputClass} value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} />
        </td>
        <td className="p-1">
          <select aria-label="Category" className={inputClass} value={draft.category} disabled={step.isSystem}
            onChange={(e) => setDraft({ ...draft, category: e.target.value })}>
            {CATEGORIES.map((c) => <option key={c}>{c}</option>)}
          </select>
        </td>
        <td className="p-1">
          <input aria-label="Jira status" className={inputClass} value={draft.jiraStatus ?? ""} onChange={(e) => setDraft({ ...draft, jiraStatus: e.target.value })} />
        </td>
        <td className="p-1">
          <select aria-label="Move automatically when" className={inputClass} value={draft.autoAdvanceWhen ?? ""}
            onChange={(e) => setDraft({ ...draft, autoAdvanceWhen: e.target.value })}>
            {AUTO_WHEN.map((w) => <option key={w} value={w}>{w || "never"}</option>)}
          </select>
          <select aria-label="Move automatically to" className={`${inputClass} mt-1`} value={draft.autoAdvanceTo ?? ""}
            onChange={(e) => setDraft({ ...draft, autoAdvanceTo: e.target.value })}>
            <option value="">-</option>
            {steps.filter((s) => s.key !== step.key).map((s) => <option key={s.key} value={s.key}>{s.name}</option>)}
          </select>
        </td>
        <td className="p-1 text-center">
          <input type="checkbox" aria-label="Initial step" checked={!!draft.isInitial} onChange={(e) => setDraft({ ...draft, isInitial: e.target.checked })} />
        </td>
        <td className="space-x-1 whitespace-nowrap p-1">
          <button type="button" className={primaryClass} disabled={busy || !draft.name.trim()} onClick={() => run(() => saveFlowStep(step.key, toStepRequest(draft)))}>Save</button>
          <button type="button" className={buttonClass} onClick={() => setDraft(null)}>Cancel</button>
        </td>
      </tr>
    );
  }

  const target = steps.find((s) => s.key === step.autoAdvanceTo);
  return (
    <tr data-testid={`flow-step-${step.key}`}>
      <td className="p-1 font-mono text-xs">{step.key}</td>
      <td className="p-1">{step.name}</td>
      <td className="p-1 text-xs">{step.category}</td>
      <td className="p-1 text-xs">{step.jiraStatus || "-"}</td>
      <td className="p-1 text-xs">{step.autoAdvanceWhen ? `${step.autoAdvanceWhen} → ${target?.name ?? step.autoAdvanceTo}` : "-"}</td>
      <td className="p-1 text-center">{step.isInitial ? "✓" : ""}</td>
      <td className="space-x-1 whitespace-nowrap p-1">
        {canEdit && (
          <>
            <button type="button" className={buttonClass} aria-label={`Move ${step.name} up`} disabled={busy} onClick={() => move(-1)}>↑</button>
            <button type="button" className={buttonClass} aria-label={`Move ${step.name} down`} disabled={busy} onClick={() => move(1)}>↓</button>
            <button type="button" className={buttonClass} onClick={() => setDraft({ ...step, jiraStatus: step.jiraStatus ?? "", autoAdvanceTo: step.autoAdvanceTo ?? "", autoAdvanceWhen: step.autoAdvanceWhen ?? "" })}>Edit</button>
            {!step.isSystem && (
              <button type="button" className={buttonClass} disabled={busy} onClick={() => run(() => deleteFlowStep(step.key))}>Delete</button>
            )}
          </>
        )}
      </td>
    </tr>
  );
}

// The task flow: the steps a task moves through (with the Jira status each maps to and the moves the ScrumMaster
// makes on its own) and the flags that can be set on tasks. Changes need a login.
export default function FlowEditor() {
  const { canEdit } = useAuth();
  const [steps, setSteps] = useState([]);
  const [flags, setFlags] = useState([]);
  const [error, setError] = useState(null);
  const [newStep, setNewStep] = useState(emptyStep);
  const [newFlag, setNewFlag] = useState(emptyFlag);

  const reload = useCallback(() => {
    Promise.all([listFlowSteps(), listFlags()])
      .then(([s, f]) => {
        setSteps(s);
        setFlags(f);
      })
      .catch((e) => setError(e.message));
  }, []);
  useEffect(reload, [reload]);

  const guarded = async (action) => {
    setError(null);
    try {
      await action();
      reload();
      return true;
    } catch (e) {
      setError(e.message);
      return false;
    }
  };

  const addStep = async (event) => {
    event.preventDefault();
    if (!STEP_KEY_PATTERN.test(newStep.key)) {
      setError("The step key must start with a letter and contain only letters, digits and underscores.");
      return;
    }
    if (await guarded(() => saveFlowStep(newStep.key, toStepRequest(newStep)))) setNewStep(emptyStep);
  };

  const addFlag = async (event) => {
    event.preventDefault();
    if (!FLAG_KEY_PATTERN.test(newFlag.key)) {
      setError("The flag key may contain only letters, digits, '.', '_' and '-'.");
      return;
    }
    if (await guarded(() => saveFlag(newFlag.key, { name: newFlag.name.trim(), description: newFlag.description })))
      setNewFlag(emptyFlag);
  };

  return (
    <div className="space-y-6" data-testid="flow-editor">
      <section className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
        <h2 className="mb-1 text-lg font-semibold">Flow steps</h2>
        <p className="mb-3 text-sm text-slate-500 dark:text-slate-400">
          The steps a task moves through. New tasks start in the initial step. The ScrumMaster capability moves tasks on
          its own as set here; the Jira status is only used when the Jira mirror is configured. System steps are used by
          the agents and cannot be deleted.
        </p>
        {error && <p role="alert" className="mb-2 text-sm text-red-600 dark:text-red-400">{error}</p>}
        <table className="w-full text-left text-sm">
          <thead className="text-xs uppercase text-slate-500">
            <tr>
              <th className="p-1">Key</th><th className="p-1">Name</th><th className="p-1">Category</th>
              <th className="p-1">Jira status</th><th className="p-1">Automatic move</th><th className="p-1">Initial</th><th className="p-1" />
            </tr>
          </thead>
          <tbody>
            {steps.map((step) => (
              <StepRow key={step.key} step={step} steps={steps} canEdit={canEdit} onSaved={reload} onError={setError} />
            ))}
          </tbody>
        </table>
        {canEdit && (
          <form onSubmit={addStep} className="mt-3 grid grid-cols-2 gap-2 md:grid-cols-5" data-testid="flow-step-form">
            <input aria-label="New step key" placeholder="Key, e.g. QA" className={inputClass} value={newStep.key} onChange={(e) => setNewStep({ ...newStep, key: e.target.value })} />
            <input aria-label="New step name" placeholder="Name" className={inputClass} value={newStep.name} onChange={(e) => setNewStep({ ...newStep, name: e.target.value })} />
            <select aria-label="New step category" className={inputClass} value={newStep.category} onChange={(e) => setNewStep({ ...newStep, category: e.target.value })}>
              {CATEGORIES.map((c) => <option key={c}>{c}</option>)}
            </select>
            <input aria-label="New step Jira status" placeholder="Jira status (optional)" className={inputClass} value={newStep.jiraStatus} onChange={(e) => setNewStep({ ...newStep, jiraStatus: e.target.value })} />
            <button type="submit" className={primaryClass} disabled={!newStep.key || !newStep.name.trim()}>Add step</button>
          </form>
        )}
      </section>

      <section className="rounded-lg bg-white p-4 shadow dark:bg-slate-800">
        <h2 className="mb-1 text-lg font-semibold">Flags</h2>
        <p className="mb-3 text-sm text-slate-500 dark:text-slate-400">
          Flags mark the state of a task (for example failed, awaiting approval). In Jira they appear as labels.
        </p>
        <table className="w-full text-left text-sm">
          <thead className="text-xs uppercase text-slate-500">
            <tr><th className="p-1">Key</th><th className="p-1">Name</th><th className="p-1">Description</th><th className="p-1" /></tr>
          </thead>
          <tbody>
            {flags.map((flag) => (
              <tr key={flag.key} data-testid={`flag-${flag.key}`}>
                <td className="p-1 font-mono text-xs">{flag.key}</td>
                <td className="p-1">{flag.name}</td>
                <td className="p-1 text-xs text-slate-500 dark:text-slate-400">{flag.description}</td>
                <td className="space-x-1 whitespace-nowrap p-1">
                  {canEdit && (
                    <>
                      <button type="button" className={buttonClass} onClick={() => setNewFlag({ key: flag.key, name: flag.name, description: flag.description ?? "" })}>Edit</button>
                      {!flag.isSystem && (
                        <button type="button" className={buttonClass} onClick={() => guarded(() => deleteFlag(flag.key))}>Delete</button>
                      )}
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {canEdit && (
          <form onSubmit={addFlag} className="mt-3 grid grid-cols-2 gap-2 md:grid-cols-4" data-testid="flag-form">
            <input aria-label="Flag key" placeholder="Key, e.g. needs-design" className={inputClass} value={newFlag.key} onChange={(e) => setNewFlag({ ...newFlag, key: e.target.value })} />
            <input aria-label="Flag name" placeholder="Readable name" className={inputClass} value={newFlag.name} onChange={(e) => setNewFlag({ ...newFlag, name: e.target.value })} />
            <input aria-label="Flag description" placeholder="Description (optional)" className={inputClass} value={newFlag.description} onChange={(e) => setNewFlag({ ...newFlag, description: e.target.value })} />
            <button type="submit" className={primaryClass} disabled={!newFlag.key || !newFlag.name.trim()}>Save flag</button>
          </form>
        )}
      </section>
    </div>
  );
}
