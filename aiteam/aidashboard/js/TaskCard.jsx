import { hasFlag, MergeButton, NeedsCloserLookBadge, ReviewStuckBadge } from "./TaskDetail.jsx";
import { isReviewStuck } from "./reviewStuck.js";
import { JiraLink } from "./JiraIssues.jsx";
import ErrorIcon from "./ErrorIcon.jsx";
import { agentLastError, agentsWithErrorForIssue, errorLines } from "./agentApi.js";
import { sparringState } from "./sparringState.js";
import { needsCloserLookBadge } from "./needsCloserLookBadge.js";
import { waitingForInput as waitingForInputRule } from "./waitingForInput.js";
import { waitingDuration, showStuckIcon, STUCK_TASK_TOOLTIP } from "./waitingDuration.js";
import { descendantCapabilities } from "./groupByParent.js";
import { isSubtasksOpen, subtaskPercent } from "./subtaskExpand.js";
import { subtaskStatusClass, subtaskStatusLabel, subtaskBadgeClass, smallViewPctBadgeClass } from "./subtaskStatusColor.js";
import { useState } from "react";
import { detailLevelLayout, truncateTitle } from "./cardDetailLevel.js";
import { useAuth } from "./auth.jsx";

function hasLabelIgnoreCase(labels, label) {
  if (!label) return false;
  const target = String(label).toLowerCase();
  return (labels ?? []).some((l) => String(l).toLowerCase() === target);
}

// DFAI-447: person icon; the tooltip shows the wait and the colour turns red once it is over the threshold.
export function WaitingIcon({ waitingSince, nowMs, thresholdMinutes, testId = "ai-task-human-input-icon", tooltip }) {
  const wait = waitingDuration(waitingSince, nowMs, thresholdMinutes);
  const label = tooltip ?? (wait ? `Waiting for your input for ${wait.text}` : "Requires your input");
  const color = wait?.overThreshold ? "text-red-600" : "text-amber-500 dark:text-amber-400";
  return (
    <span data-testid={testId} role="img" title={label} aria-label={label} className={`inline-flex shrink-0 items-center ${color}`}>
      <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className="h-4 w-4">
        <path d="M10 2a4 4 0 100 8 4 4 0 000-8zM3 17a7 7 0 0114 0v1H3v-1z" />
      </svg>
    </span>
  );
}

/**
 * One task card. All shared state (merge/approve actions, subtask overrides, waiting clock) comes from
 * useTaskCardActions / useWaitingClock so that every list renders identical cards.
 */
export default function TaskCard({
  task,
  depth = 0,
  items,
  layout: baseLayout,
  working,
  childWorking,
  approvalLabels,
  cardLabels,
  jiraBaseUrl,
  workingCaps,
  agentState,
  actions,
  waiting,
  onOpen,
  expanded: expandedProp,
  onToggleExpand: onToggleExpandProp,
}) {
  // Controlled when the parent supplies onToggleExpand; otherwise the card keeps its own expansion state
  // so the expand/collapse behaviour also works where the parent only passes onOpen.
  const [localExpanded, setLocalExpanded] = useState(false);
  const controlled = typeof onToggleExpandProp === "function";
  const expanded = controlled ? expandedProp === true : localExpanded;
  const onToggleExpand = controlled ? onToggleExpandProp : () => setLocalExpanded((v) => !v);
  // Uncontrolled: an expanded card in small view is shown at medium detail (with the collapse chevron).
  const layout = !controlled && expanded && baseLayout?.level === "small" ? detailLevelLayout("medium") : baseLayout;
  const { canEdit } = useAuth();
  const setDetailKey = onOpen;
  const { subtaskOverrides, toggleSubtasks, mergeRequestedKeys, mergeBusy, mergeError, requestMerge, approveBusy, approveError, requestApprove } = actions;
  const { nowMs, waitingAlertMinutes } = waiting;
  const subtask = depth > 0;
const highlighted = working || childWorking;
const sparring = sparringState(task.flags);
const waitingForInput = waitingForInputRule(task.labels, approvalLabels, sparring?.canApprove, task.done === true);
// Backlog tasks are not started yet: a dotted border sets them apart (darker, so the dots stay visible).
const backlog = task.statusKey === "Backlog";
const keyButton = (
  <button
    type="button"
    data-testid="ai-task-key"
    aria-haspopup="dialog"
    title="Open the task and its conversation"
    onClick={(e) => { e.stopPropagation(); setDetailKey(task.key); }}
    className="min-w-0 break-words text-left font-semibold hover:underline"
  >
    {task.key}
    {working && <span className="sr-only"> (being worked on)</span>}
  </button>
);
const jiraLink = task.jiraKey && jiraBaseUrl ? (
  <span data-testid="ai-task-jira">
    <JiraLink baseUrl={jiraBaseUrl} jiraKey={task.jiraKey} />
  </span>
) : null;
const editButton = (
  <button
    type="button"
    data-testid="ai-task-chat-button"
    aria-haspopup="dialog"
    aria-label={canEdit ? `Open ${task.key}: edit and conversation` : `Open ${task.key} and conversation`}
    title={canEdit ? "Edit the task" : "Open the task"}
    onClick={() => setDetailKey(task.key)}
    className="shrink-0 rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
  >
    <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className="h-4 w-4">
      <path d="M13.586 3.586a2 2 0 112.828 2.828l-.793.793-2.828-2.828.793-.793zM11.379 5.793L3 14.172V17h2.828l8.38-8.379-2.83-2.828z" />
    </svg>
  </button>
);
const buttons = (
  <>
    {canEdit &&
      hasFlag(task.labels, approvalLabels.readyToMergeLabel) &&
      !hasFlag(task.labels, approvalLabels.failureLabel) && (
        <MergeButton
          needsCloserLook={hasFlag(task.labels, approvalLabels.needsCloserLookLabel)}
          requested={hasFlag(task.labels, approvalLabels.mergeRequestedLabel) || mergeRequestedKeys.includes(task.key)}
          busy={mergeBusy === task.key}
          disabled={mergeBusy !== null}
          onMerge={() => requestMerge(task.key)}
          autoMergeBlocked={task.autoMergeBlocked}
        />
      )}
    {sparring?.canApprove && canEdit && (
      <button
        type="button"
        data-testid="ai-task-approve-plan-button"
        disabled={approveBusy !== null}
        onClick={() => requestApprove(task.key)}
        className="rounded bg-green-600 px-2 py-0.5 text-xs font-medium text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700"
      >
        {approveBusy === task.key ? "Approving..." : "Approve Plan"}
      </button>
    )}
    {layout.level !== "small" && editButton}
    {mergeError?.key === task.key && (
      <span data-testid="ai-task-merge-error" role="alert" className="text-xs text-red-600 dark:text-red-400">
        {mergeError.message}
      </span>
    )}
    {approveError?.key === task.key && (
      <span data-testid="ai-task-approve-error" role="alert" className="text-xs text-red-600 dark:text-red-400">
        {approveError.message}
      </span>
    )}
  </>
);
const extraBadges = (
  <>
    {cardLabels
      .filter((l) => (task.labels ?? []).includes(l) && !hasFlag([l], approvalLabels.readyToMergeLabel) && !hasFlag([l], approvalLabels.approvalLabel))
      .map((l) => (
      <span
        key={l}
        data-testid="ai-task-label-badge"
        className={`rounded bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200 px-2 py-0.5 text-xs`}
      >
        {l}
      </span>
    ))}
    {hasFlag(task.labels, approvalLabels.approvalLabel) && (
      <span
        data-testid="ai-task-awaiting-approval-badge"
        title="Awaiting approval"
        className={`rounded bg-yellow-100 text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200 px-2 py-0.5 text-xs`}
      >
        Awaiting approval
      </span>
    )}
    {!mergeRequestedKeys.includes(task.key) && needsCloserLookBadge(task, approvalLabels) &&<NeedsCloserLookBadge />}
    {isReviewStuck(task.labels, approvalLabels) && <ReviewStuckBadge />}
    {(task.queuedBehind ?? []).length > 0 && (
      <span
        data-testid="ai-task-queued-badge"
        title={`Queued behind ${task.queuedBehind.join(", ")}`}
        className="rounded bg-slate-200 px-2 py-0.5 text-xs text-slate-800 dark:bg-slate-600 dark:text-slate-100"
      >
        Queued
      </span>
    )}
  </>
);
const statusBadge = (
  <span
    data-testid="ai-task-status-badge"
    title={task.reviewTotal > 0 ? `${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
    aria-label={task.reviewTotal > 0 ? `${task.status}, ${task.reviewResolved} of ${task.reviewTotal} review comments solved` : undefined}
    className="rounded bg-slate-100 dark:bg-slate-700 px-2 py-0.5 text-xs"
  >
    {task.status}{task.reviewTotal > 0 ? ` ${task.reviewResolved}/${task.reviewTotal}` : ''}
  </span>
);
// Small view only: percentage of completed subtasks, shown when the task has subtasks.
const pctLabel = layout.level === "small" && task.subtaskTotal > 0 ? (
  <span
    data-testid="ai-task-pct"
    title={`${task.subtaskDone} of ${task.subtaskTotal} subtasks done`}
    aria-label={`Progress ${subtaskPercent(task)}%; ${task.subtaskDone} of ${task.subtaskTotal} subtasks done`}
    className={`rounded ${smallViewPctBadgeClass(subtaskPercent(task))} px-1.5 py-0.5 text-xs`}
  >
    {subtaskPercent(task)}%
  </span>
) : null;
// Small view only: one chip per distinct capability working on this task or any of its descendants.
const capabilityChips = layout.level === "small"
  ? descendantCapabilities(items, workingCaps, task.key).map((cap) => (
      <span
        key={cap}
        data-testid="ai-task-capability"
        className="rounded bg-blue-100 text-blue-800 dark:bg-blue-900 dark:text-blue-200 px-1.5 py-0.5 text-xs"
      >
        {cap}
      </span>
    ))
  : null;
// The server aggregates a parent's waitingSince from all subtasks; ignore a value that only comes from Done subtasks,
// unless the parent itself is waiting (its own timestamp was replaced server-side, so keep the closest available one).
const openSubWaits = (task.subtasks ?? []).filter((s) => !s.done && s.waitingSince).map((s) => s.waitingSince);
const doneSubWaits = (task.subtasks ?? []).filter((s) => s.done && s.waitingSince).map((s) => s.waitingSince);
const taskWaitingSince =
  task.waitingSince && doneSubWaits.includes(task.waitingSince) && !openSubWaits.includes(task.waitingSince)
    ? openSubWaits.sort()[0] ?? (waitingForInput ? task.waitingSince : null)
    : task.waitingSince;
const waitingIconShown = layout.level === "small" && !task.done && (waitingForInput || taskWaitingSince);
const humanInputIcon = waitingIconShown ? (
  <WaitingIcon waitingSince={taskWaitingSince} nowMs={nowMs} thresholdMinutes={waitingAlertMinutes} />
) : layout.level === "small" && showStuckIcon(task.stuck, waitingIconShown) ? (
  <WaitingIcon testId="ai-task-stuck-icon" tooltip={STUCK_TASK_TOOLTIP} />
) : null;
const rightGroup = (
  <span data-testid="ai-task-right-group" className="ml-auto flex flex-wrap items-center justify-end min-w-0 gap-1">
    {extraBadges}
    {capabilityChips}
    {pctLabel}
    {statusBadge}
    {buttons}
    {humanInputIcon}
  </span>
);
const workingDot = working ? (
  <span data-testid="ai-task-working-indicator" aria-hidden="true" title="Being worked on" className="inline-block h-2 w-2 shrink-0 animate-pulse rounded-full bg-blue-600" />
) : null;
const openClass = "min-w-0 flex-1 text-left";
const openProps = {
  type: "button",
  "aria-haspopup": "dialog",
  "aria-label": `Open ${task.key}: ${task.summary}`,
  title: "Open the task and its conversation",
  onClick: () => setDetailKey(task.key),
};
const canCollapse = expanded && typeof onToggleExpand === "function";
const ignoreSmall = 'button, a, input, select, textarea, [data-testid="ai-task-right-group"]';
const ignoreMedium = 'button, a, input, select, textarea, [data-testid="ai-task-right-group"], [data-testid="ai-task-jira"]';
const smallOpenProps = controlled
  ? {
      type: "button",
      "aria-expanded": false,
      "aria-label": `Expand ${task.key}: ${task.summary}`,
      title: "Show more",
      onClick: (e) => { e.stopPropagation(); onToggleExpand(); },
    }
  : openProps;
const collapseButton = canCollapse ? (
  <button
    type="button"
    data-testid="ai-task-collapse"
    aria-expanded="true"
    aria-label="Collapse to small view"
    title="Collapse to small view"
    onClick={(e) => { e.stopPropagation(); onToggleExpand(); }}
    className="rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
  >
    <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className="h-4 w-4 rotate-180">
      <path fillRule="evenodd" d="M5.23 7.21a.75.75 0 011.06.02L10 11.17l3.71-3.94a.75.75 0 111.08 1.04l-4.25 4.5a.75.75 0 01-1.08 0l-4.25-4.5a.75.75 0 01.02-1.06z" clipRule="evenodd" />
    </svg>
  </button>
) : null;
  return (
<li
  key={task.key}
  data-testid="ai-task-card"
  data-working={working ? "true" : "false"}
  data-child-working={childWorking ? "true" : "false"}
  data-backlog={backlog ? "true" : "false"}
  data-subtask={subtask ? "true" : undefined}
  style={subtask ? { marginLeft: `${depth * 1.5}rem` } : undefined}
  className={
    "rounded border-2 p-3 " +
    (subtask ? "border-l-4 " : "") +
    (backlog ? "border-dotted " : "") +
    (highlighted
      ? "border-blue-600 ring-2 ring-blue-300"
      : backlog
        ? "border-slate-400 dark:border-slate-500"
        : "border-slate-200 dark:border-slate-700")
  }
>
  <div className="flex items-start justify-between gap-2">
  <div className="min-w-0 flex-1">
  {layout.level === "small" ? (
    <div
      data-testid="ai-task-line"
      className="flex flex-wrap items-center gap-x-2 gap-y-1"
      onClick={onToggleExpand ? (e) => { if (!e.target.closest(ignoreSmall)) onToggleExpand(); } : undefined}
    >
      {keyButton}
      {workingDot}
      <button {...smallOpenProps} data-testid="ai-task-open" className="min-w-0 break-words text-left text-sm">
        {truncateTitle(task.summary, 20)}
      </button>
      {rightGroup}
    </div>
  ) : layout.level === "medium" ? (
    <>
      <div
        className={"flex items-start justify-between gap-2" + (canCollapse ? " cursor-pointer" : "")}
        onClick={canCollapse ? (e) => { if (!e.target.closest(ignoreMedium)) onToggleExpand(); } : undefined}
      >
        <div className="flex min-w-0 flex-row flex-wrap items-center gap-x-2 gap-y-1">
          {collapseButton}
          {keyButton}
          {jiraLink}
          {workingDot}
        </div>
        {rightGroup}
      </div>
      <button {...openProps} data-testid="ai-task-open" className="mt-1 block w-full text-left">
        <p className="break-words text-sm">{task.summary}</p>
      </button>
      <div className="mt-1 flex items-end justify-between gap-2">
        <button {...openProps} data-testid="ai-task-open-description" className={openClass}>
          {task.description && (
            <p className="line-clamp-3 whitespace-pre-line text-xs text-slate-500 dark:text-slate-400">
              {task.description}
            </p>
          )}
        </button>
      </div>
    </>
  ) : (
    <>
  <div className="flex items-start justify-between gap-2">
    {/* Key with the Jira link next to it. The link is outside the open buttons (no link inside a button). */}
    <div className="flex min-w-0 flex-row flex-wrap items-center gap-x-2 gap-y-1">
      {keyButton}
      {jiraLink}
    </div>
    {rightGroup}
  </div>
  <div className="mt-1 flex items-end justify-between gap-2">
    <button
      type="button"
      data-testid="ai-task-open"
      aria-haspopup="dialog"
      aria-label={`Open ${task.key}: ${task.summary}`}
      title="Open the task and its conversation"
      onClick={() => setDetailKey(task.key)}
      className="min-w-0 flex-1 text-left"
    >
      <p className="break-words text-sm">{task.summary}</p>
      {task.description && (
        <p className="mt-1 line-clamp-3 whitespace-pre-line text-xs text-slate-500 dark:text-slate-400">
          {task.description}
        </p>
      )}
    </button>
  </div>
    </>
  )}
  {layout.level !== "small" && task.subtaskTotal > 0 && (() => {
    const pct = subtaskPercent(task);
    const text = `${task.subtaskDone} of ${task.subtaskTotal} subtasks completed; progress ${pct}%`;
    const open = isSubtasksOpen(task, subtaskOverrides);
    return (
      <div className="mt-2 flex items-center gap-2">
        <span
          data-testid="ai-task-subtask-badge"
          title={text}
          aria-label={text}
          className={`rounded ${subtaskBadgeClass(task.subtaskDone, task.subtaskTotal, task.subtasks)} px-2 py-0.5 text-xs`}
        >
          ● {task.subtaskTotal} {task.subtaskTotal === 1 ? "subtask" : "subtasks"} · {pct}%
        </span>
        <button
          type="button"
          data-testid="ai-task-subtasks-toggle"
          aria-expanded={open}
          aria-label={open ? "Collapse subtasks" : "Expand subtasks"}
          title={open ? "Collapse subtasks" : "Expand subtasks"}
          onClick={() => toggleSubtasks(task)}
          className="rounded p-1 text-slate-600 hover:bg-slate-200 dark:text-slate-300 dark:hover:bg-slate-700"
        >
          <svg aria-hidden="true" viewBox="0 0 20 20" fill="currentColor" className={"h-4 w-4 transition-transform " + (open ? "rotate-180" : "")}>
            <path fillRule="evenodd" d="M5.23 7.21a.75.75 0 011.06.02L10 11.17l3.71-3.94a.75.75 0 111.08 1.04l-4.25 4.5a.75.75 0 01-1.08 0l-4.25-4.5a.75.75 0 01.02-1.06z" clipRule="evenodd" />
          </svg>
        </button>
      </div>
    );
  })()}
  {layout.level !== "small" && task.subtaskTotal > 0 && (() => {
    // DFAI-354: collapsed shows no subtask list; expanded shows the short list (subtask cards stay hidden).
    if (!isSubtasksOpen(task, subtaskOverrides)) return null;
    const shown = task.subtasks ?? [];
    return shown.length > 0 ? (
    <ul data-testid="ai-task-subtasks" className="mt-2 space-y-1 border-t border-slate-200 pt-2 text-xs dark:border-slate-700">
      {shown.map((sub) => (
        <li key={sub.key} data-testid="ai-task-subtask" className="flex items-center justify-between gap-2">
          <button
            type="button"
            onClick={() => setDetailKey(sub.key)}
            className={"min-w-0 flex-1 break-words text-left hover:underline " + (sub.done ? "text-slate-500 line-through" : "")}
          >
            <span className="font-semibold">{sub.key}</span> {sub.summary}
          </button>
          {!sub.done && (sub.waitingSince || waitingForInputRule(sub.flags, approvalLabels, false)) && (
            <WaitingIcon
              waitingSince={sub.waitingSince}
              nowMs={nowMs}
              thresholdMinutes={waitingAlertMinutes}
              testId="ai-task-subtask-human-input-icon"
            />
          )}
          <span className={"shrink-0 rounded px-2 py-0.5 " + subtaskStatusClass(sub)}>{subtaskStatusLabel(sub, approvalLabels.mergeRequestedLabel, mergeRequestedKeys)}</span>
        </li>
      ))}
    </ul>
    ) : null;
  })()}
  </div>
  {(() => {
    const failing = agentsWithErrorForIssue(agentState.agents, task.key, agentState.nowMs);
    return failing.length > 0 ? (
      <ErrorIcon
        className="shrink-0 pt-1"
        label={`${task.key} error`}
        lines={failing.flatMap((a) => errorLines(agentLastError(a, agentState.nowMs), a.name))}
      />
    ) : null;
  })()}
  </div>
  {hasLabelIgnoreCase(task.labels, approvalLabels.clarificationLabel) && (
    <div className="mt-2">
      <span className="text-xs font-semibold text-yellow-700 dark:text-yellow-300">Needs your answer</span>
    </div>
  )}
</li>
  );
}
