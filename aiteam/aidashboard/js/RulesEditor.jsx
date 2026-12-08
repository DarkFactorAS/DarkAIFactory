import { useCallback, useEffect, useState } from "react";
import { useAuth } from "./auth.jsx";
import {
  createCapabilityRule,
  deleteCapabilityRule,
  getBuiltInRules,
  getCapabilityRules,
  reorderCapabilityRules,
  setCapabilityRuleEnabled,
  setRulesetEnabled,
  updateCapabilityRule,
} from "./agentApi.js";

const KEY_PATTERN = /^[a-z0-9][a-z0-9-]{0,63}$/;
export const MAX_RULE_TEXT_LENGTH = 4000;
const MAX_SORT_ORDER = 100000;

// Client-side check matching the server rules. Returns an error message or null.
export function validateRule({ ruleKey, sortOrder, ruleText }) {
  if (!KEY_PATTERN.test(ruleKey.trim().toLowerCase())) {
    return "The rule key must be 1-64 lowercase letters, digits or hyphens and start with a letter or digit.";
  }
  const text = ruleText.trim();
  if (text.length === 0 || text.length > MAX_RULE_TEXT_LENGTH) {
    return `The rule text is required (max ${MAX_RULE_TEXT_LENGTH} characters).`;
  }
  const order = Number(sortOrder);
  if (!Number.isInteger(order) || order < 0 || order > MAX_SORT_ORDER) {
    return `The sort order must be a whole number between 0 and ${MAX_SORT_ORDER}.`;
  }
  return null;
}

const inputClass = "w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-1 text-sm";
const buttonClass = "rounded border border-slate-300 dark:border-slate-600 px-2 py-0.5 text-xs disabled:opacity-50";
const primaryClass =
  "rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-xs font-semibold text-white disabled:opacity-50";

const emptyDraft = (rules) => ({
  ruleKey: "",
  sortOrder: String(rules.reduce((max, rule) => Math.max(max, rule.sortOrder), 0) + 10),
  ruleText: "",
  enabled: true,
});

// Moves the rule at fromIndex so it ends up at toIndex and renumbers the list 10, 20, 30, ... (the server does the same).
export function moveRule(rules, fromIndex, toIndex) {
  const next = [...rules];
  const [moved] = next.splice(fromIndex, 1);
  next.splice(toIndex, 0, moved);
  return next.map((rule, index) => ({ ...rule, sortOrder: (index + 1) * 10 }));
}

// Target index for a drop: dropSlot is the gap the rule was dropped into (0 = before the first rule, n = after the last).
// Returns null when the drop would not change the order.
export function dropTarget(fromIndex, dropSlot) {
  const toIndex = dropSlot > fromIndex ? dropSlot - 1 : dropSlot;
  return toIndex === fromIndex ? null : toIndex;
}

const DROP_LINE = "0 0 0 0 transparent";
const dropShadow = (edge) =>
  edge === "top" ? "0 -3px 0 0 #0ea5e9" : edge === "bottom" ? "0 3px 0 0 #0ea5e9" : DROP_LINE;

function GripIcon() {
  return (
    <svg viewBox="0 0 24 24" className="h-4 w-4" fill="currentColor" aria-hidden="true">
      <circle cx="9" cy="6" r="1.5" />
      <circle cx="15" cy="6" r="1.5" />
      <circle cx="9" cy="12" r="1.5" />
      <circle cx="15" cy="12" r="1.5" />
      <circle cx="9" cy="18" r="1.5" />
      <circle cx="15" cy="18" r="1.5" />
    </svg>
  );
}

// Add or edit form for one rule. The parent saves; errors from the server are shown here.
function RuleForm({ idPrefix, initial, submitLabel, onSubmit, onCancel }) {
  const [draft, setDraft] = useState(initial);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const set = (field) => (event) =>
    setDraft((current) => ({ ...current, [field]: field === "enabled" ? event.target.checked : event.target.value }));

  async function submit(event) {
    event.preventDefault();
    const problem = validateRule(draft);
    if (problem) {
      setError(problem);
      return;
    }
    setSaving(true);
    setError(null);
    try {
      await onSubmit({
        ruleKey: draft.ruleKey.trim().toLowerCase(),
        sortOrder: Number(draft.sortOrder),
        ruleText: draft.ruleText.trim(),
        enabled: draft.enabled,
      });
    } catch (e) {
      // A 401 is handled globally (auth.jsx opens the login form).
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={submit} className="space-y-2" data-testid={`${idPrefix}-form`}>
      <div className="grid grid-cols-[1fr_6rem] gap-2">
        <div>
          <label className="block text-xs font-semibold" htmlFor={`${idPrefix}-key`}>
            Key
          </label>
          <input
            id={`${idPrefix}-key`}
            value={draft.ruleKey}
            maxLength={64}
            onChange={set("ruleKey")}
            className={inputClass}
            placeholder="my-rule"
          />
        </div>
        <div>
          <label className="block text-xs font-semibold" htmlFor={`${idPrefix}-order`}>
            Order
          </label>
          <input
            id={`${idPrefix}-order`}
            type="number"
            min={0}
            max={MAX_SORT_ORDER}
            step={1}
            value={draft.sortOrder}
            onChange={set("sortOrder")}
            className={inputClass}
          />
        </div>
      </div>
      <div>
        <label className="block text-xs font-semibold" htmlFor={`${idPrefix}-text`}>
          Rule
        </label>
        <textarea
          id={`${idPrefix}-text`}
          value={draft.ruleText}
          rows={4}
          maxLength={MAX_RULE_TEXT_LENGTH + 100}
          onChange={set("ruleText")}
          className={`${inputClass} font-mono`}
        />
        <p className="text-right text-xs text-slate-500 dark:text-slate-400">
          {draft.ruleText.trim().length} / {MAX_RULE_TEXT_LENGTH}
        </p>
      </div>
      <label className="flex items-center gap-2 text-xs">
        <input type="checkbox" checked={draft.enabled} onChange={set("enabled")} />
        Enabled
      </label>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex gap-2">
        <button type="submit" disabled={saving} className={primaryClass}>
          {saving ? "Saving..." : submitLabel}
        </button>
        <button type="button" className={buttonClass} onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function RuleItem({ rule, canEdit, busy, onSave, onDelete, onToggle, drag }) {
  const [editing, setEditing] = useState(false);
  const [confirming, setConfirming] = useState(false);

  if (editing) {
    return (
      <li className="rounded border border-sky-300 dark:border-sky-700 p-2">
        <RuleForm
          idPrefix={`rule-${rule.id}`}
          initial={{ ...rule, sortOrder: String(rule.sortOrder) }}
          submitLabel="Save rule"
          onSubmit={async (values) => {
            await onSave(values);
            setEditing(false);
          }}
          onCancel={() => setEditing(false)}
        />
      </li>
    );
  }

  return (
    <li
      data-testid={`rule-${rule.id}`}
      draggable={drag.enabled}
      onDragStart={drag.onDragStart}
      onDragOver={drag.onDragOver}
      onDrop={drag.onDrop}
      onDragEnd={drag.onDragEnd}
      style={{ boxShadow: dropShadow(drag.dropEdge) }}
      className={`rounded border border-slate-200 dark:border-slate-700 p-2 text-sm ${
        rule.enabled && !drag.dragging ? "" : drag.dragging ? "opacity-40" : "opacity-60"
      } ${drag.enabled ? "cursor-grab active:cursor-grabbing" : ""}`}
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2 text-xs text-slate-500 dark:text-slate-400">
          {drag.enabled && (
            <span title="Drag to reorder" className="text-slate-400 dark:text-slate-500">
              <GripIcon />
            </span>
          )}
          <span className="font-mono">#{rule.sortOrder}</span>
          <span className="font-semibold text-slate-700 dark:text-slate-200">{rule.ruleKey}</span>
          {!rule.enabled && <span className="rounded bg-slate-200 dark:bg-slate-700 px-1">disabled</span>}
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <label className="flex items-center gap-1 text-xs" title={canEdit ? undefined : "Log in to change"}>
            <input
              type="checkbox"
              checked={rule.enabled}
              disabled={!canEdit || busy}
              aria-label={`Rule ${rule.ruleKey} enabled`}
              onChange={(event) => onToggle(event.target.checked)}
            />
            {rule.enabled ? "On" : "Off"}
          </label>
          {canEdit && (
            <div className="flex items-center gap-1">
              {confirming ? (
                <>
                  <span className="text-xs">Delete {rule.ruleKey}?</span>
                  <button
                    type="button"
                    disabled={busy}
                    className={buttonClass}
                    onClick={async () => {
                      await onDelete();
                      setConfirming(false);
                    }}
                  >
                    Confirm
                  </button>
                  <button type="button" className={buttonClass} onClick={() => setConfirming(false)}>
                    Cancel
                  </button>
                </>
              ) : (
                <>
                  <button
                    type="button"
                    disabled={busy || !drag.canMoveUp}
                    className={buttonClass}
                    aria-label={`Move ${rule.ruleKey} up`}
                    title="Move up"
                    onClick={drag.onMoveUp}
                  >
                    ↑
                  </button>
                  <button
                    type="button"
                    disabled={busy || !drag.canMoveDown}
                    className={buttonClass}
                    aria-label={`Move ${rule.ruleKey} down`}
                    title="Move down"
                    onClick={drag.onMoveDown}
                  >
                    ↓
                  </button>
                  <button
                    type="button"
                    disabled={busy}
                    className={buttonClass}
                    aria-label={`Edit ${rule.ruleKey}`}
                    onClick={() => setEditing(true)}
                  >
                    Edit
                  </button>
                  <button
                    type="button"
                    disabled={busy}
                    className={buttonClass}
                    aria-label={`Delete ${rule.ruleKey}`}
                    onClick={() => setConfirming(true)}
                  >
                    Delete
                  </button>
                </>
              )}
            </div>
          )}
        </div>
      </div>
      <p className="mt-1 whitespace-pre-wrap break-words">{rule.ruleText}</p>
    </li>
  );
}

// Summary shown in the ruleset header, so the count is visible while the card is collapsed.
export function describeRuleCount(rules) {
  const disabled = rules.filter((rule) => !rule.enabled).length;
  const total = `${rules.length} ${rules.length === 1 ? "rule" : "rules"}`;
  return disabled > 0 ? `${total}, ${disabled} disabled` : total;
}

function Chevron({ expanded }) {
  return (
    <svg
      viewBox="0 0 24 24"
      className={`h-4 w-4 shrink-0 transition-transform ${expanded ? "rotate-90" : ""}`}
      fill="none"
      stroke="currentColor"
      strokeWidth="2"
      aria-hidden="true"
    >
      <path strokeLinecap="round" strokeLinejoin="round" d="M9 5l7 7-7 7" />
    </svg>
  );
}

// One ruleset, collapsed by default. The header (name, capability, rule count, enabled switch) stays visible;
// the open/closed state survives reloads after a save because the card keeps its key.
function RulesetCard({ ruleset, canEdit, onChanged }) {
  const [expanded, setExpanded] = useState(false);
  const [adding, setAdding] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  // Optimistic order shown while a reorder is saved; dropped when the reloaded rules arrive or the save fails.
  const [pendingRules, setPendingRules] = useState(null);
  const [draggedId, setDraggedId] = useState(null);
  const [dropSlot, setDropSlot] = useState(null);
  const rules = pendingRules ?? ruleset.rules;

  useEffect(() => {
    setPendingRules(null);
  }, [ruleset.rules]);

  async function saveOrder(fromIndex, toIndex) {
    const next = moveRule(rules, fromIndex, toIndex);
    setPendingRules(next);
    setBusy(true);
    setError(null);
    try {
      await reorderCapabilityRules(ruleset.name, next.map((rule) => rule.id));
      onChanged();
    } catch (e) {
      // 409: another user changed the rules; reload so the list matches the database again.
      setPendingRules(null);
      setError(e.message);
      if (e.status === 409) onChanged();
    } finally {
      setBusy(false);
    }
  }

  function clearDrag() {
    setDraggedId(null);
    setDropSlot(null);
  }

  const canDrag = canEdit && !busy && rules.length > 1;
  const dragFor = (rule, index) => ({
    enabled: canDrag,
    dragging: draggedId === rule.id,
    canMoveUp: index > 0,
    canMoveDown: index < rules.length - 1,
    onMoveUp: () => saveOrder(index, index - 1),
    onMoveDown: () => saveOrder(index, index + 1),
    dropEdge:
      draggedId === null || dropSlot === null
        ? null
        : dropSlot === index
          ? "top"
          : dropSlot === rules.length && index === rules.length - 1
            ? "bottom"
            : null,
    onDragStart: (event) => {
      event.dataTransfer.effectAllowed = "move";
      // Firefox only starts a drag when data is set.
      event.dataTransfer.setData("text/plain", String(rule.id));
      setDraggedId(rule.id);
    },
    onDragOver: (event) => {
      if (draggedId === null) return; // not one of this ruleset's rules
      event.preventDefault();
      event.dataTransfer.dropEffect = "move";
      const box = event.currentTarget.getBoundingClientRect();
      setDropSlot(event.clientY < box.top + box.height / 2 ? index : index + 1);
    },
    onDrop: (event) => {
      if (draggedId === null) return;
      event.preventDefault();
      const fromIndex = rules.findIndex((item) => item.id === draggedId);
      const toIndex = fromIndex === -1 || dropSlot === null ? null : dropTarget(fromIndex, dropSlot);
      clearDrag();
      if (toIndex !== null) saveOrder(fromIndex, toIndex);
    },
    onDragEnd: clearDrag,
  });

  // Runs a write that is not tied to a form (toggle, delete); form writes report their own errors.
  async function run(action) {
    setBusy(true);
    setError(null);
    try {
      await action();
      onChanged();
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <section
      data-testid={`ruleset-${ruleset.name}`}
      className="rounded-lg border border-slate-200 bg-white p-4 shadow-sm dark:border-slate-700 dark:bg-slate-900"
    >
      <div className="flex flex-wrap items-start justify-between gap-2">
        <h3 className="min-w-0 flex-1">
          <button
            type="button"
            aria-expanded={expanded}
            aria-controls={`ruleset-body-${ruleset.name.replace(/\W/g, "-")}`}
            onClick={() => setExpanded((value) => !value)}
            className="flex w-full items-start gap-2 rounded text-left focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            <span className="mt-1">
              <Chevron expanded={expanded} />
            </span>
            <span className="min-w-0">
              <span className="flex flex-wrap items-center gap-2">
                <span className="font-semibold">{ruleset.name}</span>
                <span className="rounded bg-sky-100 px-1.5 py-0.5 text-xs font-normal text-sky-800 dark:bg-slate-700 dark:text-sky-300">
                  {ruleset.capability}
                </span>
                <span className="text-xs font-normal text-slate-500 dark:text-slate-400">
                  {describeRuleCount(ruleset.rules)}
                </span>
              </span>
              <span className="block text-xs font-normal text-slate-500 dark:text-slate-400">{ruleset.description}</span>
            </span>
          </button>
        </h3>
        <label className="flex items-center gap-2 text-xs">
          <input
            type="checkbox"
            checked={ruleset.enabled}
            disabled={!canEdit || busy}
            aria-label={`Ruleset ${ruleset.name} enabled`}
            onChange={(e) => run(() => setRulesetEnabled(ruleset.name, e.target.checked))}
          />
          {ruleset.enabled ? "Enabled" : "Disabled (no rules sent)"}
        </label>
      </div>
      {error && (
        <p role="alert" className="mt-2 text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {expanded && (
        <div id={`ruleset-body-${ruleset.name.replace(/\W/g, "-")}`} className="mt-3">
          {rules.length === 0 ? (
            <p className="text-xs text-slate-500 dark:text-slate-400">No rules.</p>
          ) : (
            <ul
              className={`space-y-2 ${ruleset.enabled ? "" : "opacity-60"}`}
              onDragLeave={(event) => {
                if (!event.currentTarget.contains(event.relatedTarget)) setDropSlot(null);
              }}
            >
              {rules.map((rule, index) => (
                <RuleItem
                  key={rule.id}
                  rule={rule}
                  canEdit={canEdit}
                  busy={busy}
                  drag={dragFor(rule, index)}
                  onSave={async (values) => {
                    await updateCapabilityRule(rule.id, values);
                    onChanged();
                  }}
                  onDelete={() => run(() => deleteCapabilityRule(rule.id))}
                onToggle={(enabled) => run(() => setCapabilityRuleEnabled(rule.id, enabled))}
                />
              ))}
            </ul>
          )}
          {canEdit && (
            <div className="mt-3">
              {adding ? (
                <div className="rounded border border-sky-300 dark:border-sky-700 p-2">
                  <RuleForm
                    idPrefix={`new-rule-${ruleset.name.replace(/\W/g, "-")}`}
                    initial={emptyDraft(rules)}
                    submitLabel="Add rule"
                    onSubmit={async (values) => {
                      await createCapabilityRule(ruleset.name, values);
                      setAdding(false);
                      onChanged();
                    }}
                    onCancel={() => setAdding(false)}
                  />
                </div>
              ) : (
                <button type="button" className={buttonClass} onClick={() => setAdding(true)}>
                  Add rule
                </button>
              )}
            </div>
          )}
        </div>
      )}
    </section>
  );
}

// Kinds of built-in rules (BuiltInRuleKind in aiteam/shared/CapabilityBuiltInRules.cs).
export const BUILT_IN_KINDS = {
  Guardrail: {
    label: "Guardrail",
    help: "Sent in the prompt word for word, before the editable rules.",
    className: "bg-rose-100 text-rose-800 dark:bg-rose-950 dark:text-rose-300",
  },
  Contract: {
    label: "Fixed format",
    help: "Prompt structure the agent's code depends on (summarised).",
    className: "bg-violet-100 text-violet-800 dark:bg-violet-950 dark:text-violet-300",
  },
  Generated: {
    label: "Generated per task",
    help: "Text built for each issue or pull request (summarised).",
    className: "bg-slate-200 text-slate-700 dark:bg-slate-700 dark:text-slate-200",
  },
  Enforced: {
    label: "Enforced in code",
    help: "Not in the prompt: a check or permission the agent or runner enforces.",
    className: "bg-emerald-100 text-emerald-800 dark:bg-emerald-950 dark:text-emerald-300",
  },
};

export function describeBuiltInCount(rules) {
  const guardrails = rules.filter((rule) => rule.kind === "Guardrail").length;
  return `${rules.length} ${rules.length === 1 ? "rule" : "rules"}, ${guardrails} ${guardrails === 1 ? "guardrail" : "guardrails"}`;
}

function KindBadge({ kind }) {
  const info = BUILT_IN_KINDS[kind] ?? { label: kind, help: "", className: BUILT_IN_KINDS.Generated.className };
  return (
    <span title={info.help} className={`rounded px-1.5 py-0.5 text-xs font-normal ${info.className}`}>
      {info.label}
    </span>
  );
}

function LockIcon() {
  return (
    <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
      <rect x="5" y="11" width="14" height="9" rx="2" />
      <path strokeLinecap="round" d="M8 11V8a4 4 0 018 0v3" />
    </svg>
  );
}

// Read-only twin of RulesetCard for the rules that stay in code; collapsed by default.
function BuiltInRulesetCard({ ruleset }) {
  const [expanded, setExpanded] = useState(false);
  const bodyId = `built-in-body-${ruleset.name.replace(/\W/g, "-")}`;
  return (
    <section
      data-testid={`built-in-${ruleset.name}`}
      className="rounded-lg border border-slate-200 bg-white p-4 shadow-sm dark:border-slate-700 dark:bg-slate-900"
    >
      <div className="flex flex-wrap items-start justify-between gap-2">
        <h3 className="min-w-0 flex-1">
          <button
            type="button"
            aria-expanded={expanded}
            aria-controls={bodyId}
            onClick={() => setExpanded((value) => !value)}
            className="flex w-full items-start gap-2 rounded text-left focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            <span className="mt-1">
              <Chevron expanded={expanded} />
            </span>
            <span className="min-w-0">
              <span className="flex flex-wrap items-center gap-2">
                <span className="font-semibold">{ruleset.name}</span>
                <span className="rounded bg-sky-100 px-1.5 py-0.5 text-xs font-normal text-sky-800 dark:bg-slate-700 dark:text-sky-300">
                  {ruleset.capability}
                </span>
                <span className="text-xs font-normal text-slate-500 dark:text-slate-400">
                  {describeBuiltInCount(ruleset.rules)}
                </span>
              </span>
              <span className="block text-xs font-normal text-slate-500 dark:text-slate-400">{ruleset.description}</span>
            </span>
          </button>
        </h3>
        <span className="flex items-center gap-1 text-xs text-slate-500 dark:text-slate-400">
          <LockIcon />
          Always on
        </span>
      </div>
      {expanded && (
        <ul id={bodyId} className="mt-3 space-y-2">
          {ruleset.rules.map((rule) => (
            <li
              key={rule.key}
              data-testid={`built-in-rule-${ruleset.name}-${rule.key}`}
              className="rounded border border-slate-200 dark:border-slate-700 p-2 text-sm"
            >
              <div className="flex flex-wrap items-center gap-2 text-xs text-slate-500 dark:text-slate-400">
                <KindBadge kind={rule.kind} />
                <span className="font-semibold text-slate-700 dark:text-slate-200">{rule.key}</span>
              </div>
              <p className="mt-1 whitespace-pre-wrap break-words">{rule.text}</p>
              <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">{rule.explanation}</p>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

// Read-only section below the editable rules: what stays in code and why.
function BuiltInRules() {
  const [rulesets, setRulesets] = useState(null);
  const [error, setError] = useState(null);

  useEffect(() => {
    getBuiltInRules()
      .then((data) => setRulesets(Array.isArray(data) ? data : []))
      .catch((e) => setError(e.message));
  }, []);

  return (
    <div data-testid="built-in-rules" className="space-y-4 border-t border-slate-200 pt-6 dark:border-slate-700">
      <div>
        <h2 className="text-xl font-semibold">Built into the agent</h2>
        <p className="text-sm text-slate-600 dark:text-slate-300">
          Rules that stay in the agent's code, grouped like the rules above. They are always applied, cannot be turned
          off from the dashboard and change only with a new aiagent release. Guardrails are shown word for word as they
          are sent; the other kinds are summarised.
        </p>
        <ul className="mt-2 flex flex-wrap gap-x-4 gap-y-1 text-xs text-slate-600 dark:text-slate-300">
          {Object.entries(BUILT_IN_KINDS).map(([kind, info]) => (
            <li key={kind} className="flex items-center gap-1">
              <KindBadge kind={kind} />
              <span>{info.help}</span>
            </li>
          ))}
        </ul>
      </div>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {rulesets === null && !error && <p className="text-sm text-slate-500">Loading built-in rules...</p>}
      {rulesets?.map((ruleset) => (
        <BuiltInRulesetCard key={ruleset.name} ruleset={ruleset} />
      ))}
    </div>
  );
}

// Page that lists the aiAgent prompt rulesets and edits their rules. Read-only unless logged in.
export default function RulesEditor() {
  const { canEdit } = useAuth();
  const [rulesets, setRulesets] = useState(null);
  const [error, setError] = useState(null);

  const load = useCallback(() => {
    getCapabilityRules()
      .then((data) => {
        setRulesets(Array.isArray(data) ? data : []);
        setError(null);
      })
      .catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    load();
  }, [load]);

  return (
    <div data-testid="rules-editor" className="mx-auto max-w-4xl space-y-4">
      <div>
        <h2 className="text-xl font-semibold">Capability rules</h2>
        <p className="text-sm text-slate-600 dark:text-slate-300">
          Rules the aiAgent capabilities send to the LLM, one ruleset per prompt. Enabled rules are sent in order
          as a "Rules:" list; changes apply on each agent's next cycle. The security guardrails (untrusted input,
          allowed files only, no Git commands or pushes, no credentials) are built into the agent, are always sent
          first and cannot be edited here; they are listed under "Built into the agent" below.
        </p>
        {!canEdit && (
          <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">Read-only: log in to edit the rules.</p>
        )}
      </div>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      {rulesets === null && !error && <p className="text-sm text-slate-500">Loading rules...</p>}
      {rulesets?.length === 0 && (
        <p className="text-sm text-slate-500 dark:text-slate-400">
          No rulesets found. Run aiteam-dbmigration to create and seed them.
        </p>
      )}
      {rulesets?.map((ruleset) => (
        <RulesetCard key={ruleset.name} ruleset={ruleset} canEdit={canEdit} onChanged={load} />
      ))}
      <BuiltInRules />
    </div>
  );
}
