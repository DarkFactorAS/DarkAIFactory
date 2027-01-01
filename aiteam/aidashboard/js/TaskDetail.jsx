import { useCallback, useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { useToast } from "./Toast.jsx";
import { linkifyText } from "./linkify.jsx";
import { request } from "./TaskEditor.jsx";
import { sparringState } from "./sparringState.js";
import TaskEditPanel from "./TaskEditPanel.jsx";
import TaskPullRequests from "./TaskPullRequests.jsx";
import { JiraLink } from "./JiraIssues.jsx";
import { subtaskStatusClass, subtaskStatusLabel } from "./subtaskStatusColor.js";
import { needsCloserLookBadge } from "./needsCloserLookBadge.js";
import { isReviewStuck } from "./reviewStuck.js";
import ApprovalQueueDialog from "./ApprovalQueueDialog.jsx";
import useApprovalFlow from "./useApprovalFlow.js";
import { closeTask, mergeTask, moveTask, retryTask, startTask, startTaskAnyway, wontFixTask } from "./agentApi.js";

// Flag keys that gate the buttons (from /api/tasks/config); these defaults apply until it is loaded.
const DEFAULT_LABELS = {
  approvalLabel: "aiagent-awaiting-approval",
  approvedLabel: "aiagent-approved",
  mergeRequestedLabel: "aiagent-merge-requested",
  readyToMergeLabel: "aiagent-ready-to-merge",
  failureLabel: "aiagent-failed",
  needsCloserLookLabel: "aiagent-needs-closer-look",
};

export const hasFlag = (flags, flag) =>
  !!flag && (flags ?? []).some((f) => String(f).toLowerCase() === String(flag).toLowerCase());

// Amber badge shown when all review comments are solved but the Merge button is not available (DFAI-343).
export function NeedsCloserLookBadge() {
  return (
    <span data-testid="ai-task-needs-closer-look-badge" title="All review comments are solved, but the task cannot be merged yet"
      className="rounded bg-amber-100 px-2 py-0.5 text-xs text-amber-800 dark:bg-amber-900 dark:text-amber-200">
      Needs a closer look
    </span>
  );
}

// Red badge shown when the Review agent gave up on a review comment of the task, or of one of its sub-tasks.
export function ReviewStuckBadge() {
  return (
    <span data-testid="ai-task-review-stuck-badge"
      title="The Review agent could not fix a review comment. Fix or resolve it on the pull request (for a parent task: on a sub-task's pull request)."
      className="rounded bg-red-100 px-2 py-0.5 text-xs text-red-800 dark:bg-red-900 dark:text-red-200">
      Review stuck
    </span>
  );
}

// Shows why a task is queued (with a "Start task anyway" button) or that manual blockers still block it.
function QueueLines({ task, readOnly, onDone }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const queuedBehind = task.queuedBehind ?? [];
  const manualBlockers = task.manualBlockers ?? [];

  const startAnyway = async () => {
    setBusy(true);
    setError(null);
    try {
      await startTaskAnyway(task.key);
      await onDone();
    } catch (e) {
      setError(e.message || "Start task anyway failed");
    } finally {
      setBusy(false);
    }
  };

  if (queuedBehind.length === 0 && manualBlockers.length === 0) return null;
  return (
    <div className="mb-3 space-y-1 text-sm">
      {queuedBehind.length > 0 && (
        <div className="flex flex-wrap items-center gap-2">
          <span data-testid="task-queued-line">Queued behind {queuedBehind.join(", ")}</span>
          {!readOnly && (
            <button type="button" data-testid="task-start-anyway" disabled={busy} onClick={startAnyway}
              className="rounded border px-2 py-0.5 text-sm disabled:opacity-50">
              Start task anyway
            </button>
          )}
        </div>
      )}
      {manualBlockers.length > 0 && (
        <div data-testid="task-manual-blocked-line">Still blocked by {manualBlockers.join(", ")} (manual)</div>
      )}
      {error && (
        <p role="alert" className="text-red-600 dark:text-red-400">{error}</p>
      )}
    </div>
  );
}

const buttonBase ="rounded px-3 py-1 text-sm text-white disabled:opacity-50";

// The purple Merge / Force Merge button (or "Merge requested" text once requested), shared by the task dialog and the
// AI tasks cards. autoMergeBlocked is the agent's reason for not merging the pull request by itself; it is shown as a
// small hint so the button is not mistaken for "the agent will merge this".
export function MergeButton({ needsCloserLook, requested, busy, disabled, onMerge, autoMergeBlocked }) {
  if (requested) {
    return (
      <span data-testid="ai-task-merge-requested" className="rounded bg-green-100 px-2 py-0.5 text-xs text-green-800 dark:bg-green-900 dark:text-green-200">
        Merge requested
      </span>
    );
  }
  const closerLookText = autoMergeBlocked
    ? `Force merge because: ${autoMergeBlocked}`
    : "Force merge: the PR stated it needs a closer look (no further reason recorded)";
  return (
    <span className="inline-flex items-center gap-1">
      <button type="button" data-testid={needsCloserLook ? "ai-task-force-merge-button" : "ai-task-merge-button"} disabled={disabled}
        onClick={onMerge}
        className={`${buttonBase} bg-purple-600 hover:bg-purple-700 dark:bg-purple-700`}>
        {busy
          ? (needsCloserLook ? "Requesting force merge..." : "Requesting merge...")
          : (needsCloserLook ? "Force Merge" : "Merge")}
      </button>
      {autoMergeBlocked && (
        <span data-testid="ai-task-auto-merge-blocked" role="img" title={`Not merged automatically: ${autoMergeBlocked}`}
          aria-label={`Not merged automatically: ${autoMergeBlocked}`} className="cursor-help text-slate-500 dark:text-slate-400">
          ⓘ
        </span>
      )}
      {needsCloserLook && (
        <span data-testid="ai-task-closer-look-warning" role="img" title={closerLookText}
          aria-label={closerLookText} className="cursor-help text-amber-500 dark:text-amber-400">
          ⚠
        </span>
      )}
    </span>
  );
}

// The task's actions: move to a step, Start (Backlog), Approve, Merge, Retry, Close and Wont Fix. Each button shows only
// when it applies; Wont Fix is hidden while an agent works on the task.
function TaskActions({ task, config, working, autoMergeBlocked, onDone }) {
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const [mergeRequested, setMergeRequested] = useState(false);
  const labels = { ...DEFAULT_LABELS, ...Object.fromEntries(Object.entries(config).filter(([k, v]) => k in DEFAULT_LABELS && v)) };
  const flags = task.flags ?? [];
  const failed = hasFlag(flags, labels.failureLabel);
  const steps = config.steps ?? [];
  const approval = useApprovalFlow({ onApproved: () => onDone() });
  const approving = approval.busy !== null;
  const anyBusy = busy !== null || approving;

  const run = async (name, action) => {
    setBusy(name);
    setError(null);
    try {
      await action();
      if (name === "merge") {
        requestedTask.current = task;
        setMergeRequested(true);
      }
      await onDone();
    } catch (e) {
      setError(e.message || `${name} failed`);
    } finally {
      setBusy(null);
    }
  };

  const showApprove = hasFlag(flags, labels.approvalLabel) && !hasFlag(flags, labels.approvedLabel);
  const readyToMerge = hasFlag(flags, labels.readyToMergeLabel) && !failed;
  const needsCloserLook = hasFlag(flags, labels.needsCloserLookLabel);
  const labelRequested = hasFlag(flags, labels.mergeRequestedLabel);
  const mergeAlreadyRequested = labelRequested || mergeRequested;
  // Same reconciliation as the AI task cards: once the label has been seen and is later removed (merged or dequeued),
  // drop the optimistic local state so the normal Merge button returns.
  const sawLabel = useRef(false);
  useEffect(() => {
    if (labelRequested) sawLabel.current = true;
    else if (sawLabel.current) {
      sawLabel.current = false;
      setMergeRequested(false);
    }
  }, [labelRequested]);
  // The label may have been added and removed between refreshes, so its presence was never observed. Any refreshed task
  // (a new object after the request) without the label also clears the optimistic state so Merge can be retried.
  const requestedTask = useRef(null);
  useEffect(() => {
    if (mergeRequested && !labelRequested && requestedTask.current && task !== requestedTask.current) {
      requestedTask.current = null;
      setMergeRequested(false);
    }
  }, [task, mergeRequested, labelRequested]);

  return (
    <div data-testid="task-actions" className="mt-4 space-y-3 rounded border border-slate-200 p-3 dark:border-slate-700">
      {steps.length > 0 && (
        <div className="flex items-center gap-2">
          <label className="text-xs text-slate-500 dark:text-slate-400" htmlFor="task-detail-move">
            Move to
          </label>
          <select
            id="task-detail-move"
            data-testid="ai-task-move-select"
            disabled={anyBusy}
            value={task.step}
            onChange={(e) => run("move", () => moveTask(task.key, e.target.value))}
            className="rounded border border-slate-300 bg-white px-1 py-0.5 text-sm dark:border-slate-600 dark:bg-slate-900"
          >
            {steps.map((step) => (
              <option key={step.key} value={step.key}>
                {step.name}
              </option>
            ))}
          </select>
        </div>
      )}
      <div className="flex flex-wrap items-center gap-2">
        {task.step === "Backlog" && (
          <button type="button" data-testid="ai-task-start-button" disabled={anyBusy}
            onClick={() => run("start", () => startTask(task.key))}
            className={`${buttonBase} bg-blue-600 hover:bg-blue-700 dark:bg-blue-700`}>
            {busy === "start" ? "Starting..." : "Start"}
          </button>
        )}
        {showApprove && (
          <button type="button" data-testid="ai-task-approve-button" disabled={anyBusy}
            onClick={() => approval.start(task, "approve")}
            className={`${buttonBase} bg-green-600 hover:bg-green-700 dark:bg-green-700`}>
            {approving ? "Approving..." : "Approve"}
          </button>
        )}
        {readyToMerge && (
          <MergeButton needsCloserLook={needsCloserLook} requested={mergeAlreadyRequested} busy={busy === "merge"}
            disabled={anyBusy} onMerge={() => run("merge", () => mergeTask(task.key))}
            autoMergeBlocked={task.autoMergeBlocked ?? autoMergeBlocked} />
        )}
        {failed && (
          <button type="button" data-testid="ai-task-retry-button" disabled={anyBusy}
            onClick={() => run("retry", () => retryTask(task.key))}
            className={`${buttonBase} bg-red-600 hover:bg-red-700 dark:bg-red-700`}>
            {busy === "retry" ? "Retrying..." : "Retry"}
          </button>
        )}
        {failed && (
          <button type="button" data-testid="ai-task-close-button" disabled={anyBusy}
            onClick={() => run("close", () => closeTask(task.key))}
            className={`${buttonBase} bg-gray-600 hover:bg-gray-700 dark:bg-gray-700`}>
            {busy === "close" ? "Closing..." : "Close"}
          </button>
        )}
        {!working && (
          <button type="button" data-testid="ai-task-wontfix-button" disabled={anyBusy}
            onClick={() => {
              if (window.confirm(`Close ${task.key} as Won't Fix? Its open pull requests will be closed and their branches deleted, except branches of fork pull requests, base/default branches, and branches used by other open pull requests, which are kept.`)) {
                run("wontfix", () => wontFixTask(task.key));
              }
            }}
            className={`${buttonBase} bg-green-600 hover:bg-green-700 dark:bg-green-700`}>
            {busy === "wontfix" ? "Closing..." : "Wont Fix"}
          </button>
        )}
        {working && <span className="text-xs text-blue-700 dark:text-blue-300">An agent is working on this task.</span>}
      </div>
      <ApprovalQueueDialog {...approval.dialog} />
      {(error || approval.error) && (
        <p role="alert" className="text-xs text-red-600 dark:text-red-400">
          {error || approval.error.message}
        </p>
      )}
    </div>
  );
}

const CONVERSATION_POLL_MS = 15000;
const MAX_COMMENT_LENGTH = 10000;

export function formatCommentTime(value) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "";
  return date.toLocaleString(undefined, {
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
  });
}

function snippet(text, max = 80) {
  const line = String(text ?? "").replace(/\s+/g, " ").trim();
  return line.length > max ? `${line.slice(0, max)}...` : line;
}

// Links a snippet, but leaves the last (possibly cut) word plain when truncated.
function linkifySnippet(text) {
  const normalized = String(text ?? "").replace(/\s+/g, " ").trim();
  const max = 80;
  if (normalized.length <= max) return linkifyText(normalized);
  const value = snippet(text, max);
  const body = value.slice(0, -3);
  const cut = body.search(/\s\S*$/);
  if (cut < 0) return value;
  return [...linkifyText(body.slice(0, cut)), body.slice(cut) + "..."];
}

const MODE_STORAGE_KEY = "aiagent.composer.mode";
const COMMENT_MODES = [
  { value: "quick-task", label: "Quick task" },
  { value: "tech-discussion", label: "Tech discussion" },
];

function readStoredMode() {
  try {
    const stored = localStorage.getItem(MODE_STORAGE_KEY);
    if (COMMENT_MODES.some((m) => m.value === stored)) return stored;
  } catch {
    // storage unavailable
  }
  return COMMENT_MODES[0].value;
}

// One chat line: author, date/time and text. Agents on the left, people on the right, system notes centred.
function ChatMessage({ comment, repliedTo, canReply, onReply }) {
  const lines = String(comment.body ?? "").split(/\r?\n/);
  const firstLine = lines.find((l) => l.trim()) ?? "";
  // Comments of more than 5 lines start collapsed; the state is per comment and survives the periodic refresh.
  const [collapsed, setCollapsed] = useState(lines.length > 5);
  if (comment.authorType === "System") {
    return (
      <li data-testid="chat-message" data-author-type="System" className="py-1 text-center text-xs text-slate-500 dark:text-slate-400">
        <span className="font-semibold">{comment.author}</span> · {formatCommentTime(comment.created)} · {linkifyText(comment.body)}
      </li>
    );
  }

  const isUser = comment.authorType === "User";
  return (
    <li data-testid="chat-message" data-author-type={comment.authorType} data-collapsed={collapsed} className={`flex ${isUser ? "justify-end" : "justify-start"}`}>
      <div
        className={
          "min-w-0 max-w-[85%] rounded-lg px-3 py-2 text-sm shadow-sm " +
          (isUser
            ? "bg-sky-100 text-slate-900 dark:bg-sky-900/60 dark:text-slate-100"
            : "bg-slate-100 text-slate-900 dark:bg-slate-700 dark:text-slate-100")
        }
      >
        <button
          type="button"
          data-testid="chat-toggle"
          aria-expanded={!collapsed}
          onClick={() => setCollapsed((c) => !c)}
          className="mb-1 flex w-full flex-wrap items-baseline gap-x-2 text-left text-xs"
        >
          <span aria-hidden="true">{collapsed ? "▸" : "▾"}</span>
          <span className="font-semibold">
            {isUser ? "" : "🤖 "}
            {comment.author}
          </span>
          <time dateTime={comment.created} className="text-slate-500 dark:text-slate-400">
            {formatCommentTime(comment.created)}
          </time>
        </button>
        {collapsed ? (
          <p data-testid="chat-collapsed-preview" className="min-w-0 truncate">
            {firstLine}
          </p>
        ) : (
          <>
            {repliedTo && (
              <p
                data-testid="chat-reply-quote"
                className="mb-1 border-l-2 border-slate-400 pl-2 text-xs italic text-slate-600 dark:border-slate-500 dark:text-slate-300"
              >
                ↪ {repliedTo.author}: {linkifySnippet(repliedTo.body)}
              </p>
            )}
            <p className="whitespace-pre-wrap break-words">{linkifyText(comment.body)}</p>
            {canReply && (
              <button
                type="button"
                data-testid="chat-reply-button"
                onClick={() => onReply(comment)}
                className="mt-1 text-xs font-semibold text-sky-700 hover:underline dark:text-sky-400"
              >
                Reply
              </button>
            )}
          </>
        )}
      </div>
    </li>
  );
}

// The task in a dialog: title and description (editable when logged in) and the conversation between people and the
// AI agents. Logged-in users can write comments and reply to an agent's comment; when the task waits for clarification
export default function TaskDetail({ taskKey, reviewCounts = null, working = false, readOnly = false, autoMergeBlocked, onClose, onChanged, onOpenTask }) {
  const { canEdit: authCanEdit, openLogin } = useAuth();
  const showToast = useToast();
  const canEdit = authCanEdit && !readOnly;
  const [task, setTask] = useState(null);
  const [config, setConfig] = useState({});
  const [comments, setComments] = useState([]);
  const [error, setError] = useState(null);
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState("");
  const [replyTo, setReplyTo] = useState(null);
  const [sending, setSending] = useState(false);
  const [sendError, setSendError] = useState(null);
  const [notice, setNotice] = useState(null);
  const [mode, setMode] = useState(readStoredMode);
  const [creatingTasks, setCreatingTasks] = useState(false);
  const creatingTasksRef = useRef(false);
  const [subtaskOpen, setSubtaskOpen] = useState(false);
  const [subtaskTitle, setSubtaskTitle] = useState("");
  const [subtaskDescription, setSubtaskDescription] = useState("");
  const [subtaskSaving, setSubtaskSaving] = useState(false);
  const [subtaskError, setSubtaskError] = useState(null);
  const subtaskSavingRef = useRef(false);
  const chatEnd = useRef(null);
  const textArea = useRef(null);
  const dialog = useRef(null);
  const lastCount = useRef(0);
  const path = encodeURIComponent(taskKey);
  // Always holds the path of the task currently shown, so responses for a previously selected task can be ignored.
  const currentPath = useRef(path);
  currentPath.current = path;

  // Switching to another task (e.g. via a subtask link) must not carry over state of the previous one.
  useEffect(() => {
    setTask(null);
    setComments([]);
    setEditing(false);
    setReplyTo(null);
    setText("");
    setSendError(null);
    setNotice(null);
    setSubtaskOpen(false);
    setSubtaskTitle("");
    setSubtaskDescription("");
    setSubtaskError(null);
  }, [taskKey]);

  const loadTask = useCallback(
    () =>
      request(`/api/agent-tasks/${path}`)
        .then((data) => {
          if (currentPath.current !== path) return;
          setTask(data);
          setError(null);
        })
        .catch((e) => {
          if (currentPath.current === path) setError(e.message);
        }),
    [path],
  );
  const loadConversation = useCallback(
    () =>
      request(`/api/tasks/${path}/conversation`)
        .then((data) => {
          if (currentPath.current !== path) return;
          setComments(Array.isArray(data) ? data : []);
        })
        .catch((e) => {
          if (currentPath.current === path) setError(e.message);
        }),
    [path],
  );

  useEffect(() => {
    loadTask();
    loadConversation();
    request("/api/tasks/config").then(setConfig).catch(() => {});
    const timer = setInterval(() => {
      loadConversation();
      loadTask();
    }, CONVERSATION_POLL_MS);
    return () => clearInterval(timer);
  }, [loadTask, loadConversation]);

  // Keep the newest message in view when messages arrive.
  useEffect(() => {
    if (comments.length !== lastCount.current) {
      lastCount.current = comments.length;
      chatEnd.current?.scrollIntoView?.({ block: "end" });
    }
  }, [comments]);

  // Focus the dialog once on mount (not on every re-render, which would steal focus from the comment field).
  useEffect(() => {
    if (!dialog.current?.contains(document.activeElement)) dialog.current?.focus();
  }, []);

  // Keep the latest onClose in a ref so the Escape listener is registered only once.
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;
  useEffect(() => {
    const onKey = (e) => e.key === "Escape" && onCloseRef.current();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  const stepName = (config.steps ?? []).find((s) => s.key === task?.step)?.name ?? task?.step;
  const clarificationLabel = config.clarificationLabel ?? "aiagent-needs-clarification";
  const waitingForAnswer = (task?.flags ?? []).some((f) => String(f).toLowerCase() === clarificationLabel.toLowerCase());
  const sparring = sparringState(task?.flags);
  const byId = new Map(comments.map((c) => [c.id, c]));

  const startReply = (comment) => {
    setReplyTo(comment);
    textArea.current?.focus();
  };

  async function send(event) {
    event.preventDefault();
    const body = text.trim();
    if (!body || sending) return;
    setSending(true);
    setSendError(null);
    setNotice(null);
    try {
      const result = await request(`/api/tasks/${path}/comments`, {
        method: "POST",
        // Every comment on a sparring task is part of the discussion (the server enforces this as well).
        body: JSON.stringify({ text: body, replyToId: replyTo?.id ?? null, mode: sparring ? "tech-discussion" : mode }),
      });
      setText("");
      setReplyTo(null);
      onChanged?.();
      showToast(result?.resumed ? "Answer sent. The agent continues with the task." : "Comment sent.");
      onClose?.();
    } catch (e) {
      if (e.status === 401) openLogin?.();
      setSendError(e.message);
    } finally {
      setSending(false);
    }
  }

  // Manual trigger of the create_tasks triage. The ref guards double clicks before the state re-renders.
  async function createTasks() {
    if (creatingTasksRef.current) return;
    creatingTasksRef.current = true;
    setCreatingTasks(true);
    setSendError(null);
    setNotice(null);
    try {
      await request(`/api/tasks/${path}/create-tasks`, { method: "POST" });
      onChanged?.();
      showToast("Create AI tasks requested. The Tech lead creates the tasks from the discussion.");
      onClose?.();
    } catch (e) {
      if (e.status === 401) openLogin?.();
      setSendError(e.message);
    } finally {
      creatingTasksRef.current = false;
      setCreatingTasks(false);
    }
  }

  const createTasksRequested = (task?.flags ?? []).some((f) => String(f).toLowerCase() === "aiagent-create-tasks");

  const canAddSubtask = canEdit && task && !editing && task.issueType !== "Sub-task";

  function closeSubtaskForm() {
    setSubtaskOpen(false);
    setSubtaskTitle("");
    setSubtaskDescription("");
    setSubtaskError(null);
  }

  // Creates a subtask under the local parent task. The ref guards double clicks.
  async function createSubtask(e) {
    e?.preventDefault();
    if (subtaskSavingRef.current) return;
    if (!subtaskTitle.trim() || !subtaskDescription.trim()) return;
    subtaskSavingRef.current = true;
    setSubtaskSaving(true);
    setSubtaskError(null);
    try {
      await request(`/api/agent-tasks/${path}/subtasks`, {
        method: "POST",
        body: JSON.stringify({ title: subtaskTitle.trim(), description: subtaskDescription.trim() }),
      });
      closeSubtaskForm();
      await loadTask();
      onChanged?.();
      showToast("Subtask created. It starts in Backlog.");
    } catch (err) {
      if (err.status === 401) openLogin?.();
      setSubtaskError(err.message);
    } finally {
      subtaskSavingRef.current = false;
      setSubtaskSaving(false);
    }
  }

  // Approves the plan of a sparring task; the Tech lead then creates the sub-tasks. The approval flow asks whether to
  // queue or run now when other tasks of the project are running, and guards double clicks.
  const planApproval = useApprovalFlow({
    onApproved: () => {
      onChanged?.();
      showToast("Plan approved. The Tech lead creates the sub-tasks.");
      onClose?.();
    },
    onError: (e) => {
      if (e.status === 401) openLogin?.();
    },
  });
  const approving = planApproval.busy !== null;
  const approvePlan = () => {
    setSendError(null);
    setNotice(null);
    planApproval.start({ key: taskKey }, "approve-plan");
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 p-4"
      onMouseDown={(e) => e.target === e.currentTarget && onClose()}
    >
      <ApprovalQueueDialog {...planApproval.dialog} />
      <section
        ref={dialog}
        tabIndex={-1}
        role="dialog"
        aria-modal="true"
        aria-label={`Task ${taskKey}`}
        data-testid="task-detail"
        className="flex max-h-[calc(100vh-2rem)] w-full max-w-3xl flex-col rounded-lg bg-white shadow-xl outline-none dark:bg-slate-800"
      >
        <header className="flex items-start justify-between gap-3 border-b border-slate-200 p-4 dark:border-slate-700">
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-semibold">{taskKey}</span>
              {stepName && (
                <span className="rounded bg-slate-100 px-2 py-0.5 text-xs dark:bg-slate-700">{stepName}</span>
              )}
              {task?.jiraKey && <JiraLink baseUrl={config.jiraBaseUrl} jiraKey={task.jiraKey} />}
              {task && needsCloserLookBadge({ ...reviewCounts, labels: task.flags }, { ...DEFAULT_LABELS, ...config }) && (
                <NeedsCloserLookBadge />
              )}
              {task && isReviewStuck(task.flags, { ...DEFAULT_LABELS, ...config }) && <ReviewStuckBadge />}
              {waitingForAnswer && (
                <span data-testid="task-detail-waiting" className="rounded bg-yellow-100 px-2 py-0.5 text-xs text-yellow-800 dark:bg-yellow-900 dark:text-yellow-200">
                  Waiting for your answer
                </span>
              )}
            </div>
            {!editing && <h2 className="mt-1 break-words text-lg font-semibold">{task?.title}</h2>}
          </div>
          <div className="flex shrink-0 gap-2">
            {canEdit && task && !editing && (
              <button type="button" data-testid="task-detail-edit" onClick={() => setEditing(true)} className="rounded border px-2 py-0.5 text-sm">
                Edit
              </button>
            )}
            <button type="button" aria-label="Close" onClick={onClose} className="rounded px-2 py-0.5 text-lg leading-none hover:bg-slate-200 dark:hover:bg-slate-700">
              ×
            </button>
          </div>
        </header>

        <div className="min-h-0 flex-1 overflow-y-auto p-4">
          {error && (
            <p role="alert" className="mb-2 text-sm text-red-600 dark:text-red-400">
              Unable to load the task: {error}
            </p>
          )}
          {task && (
            <QueueLines
              task={{ ...task, key: task.key ?? taskKey }}
              readOnly={readOnly}
              onDone={async () => {
                await loadTask();
                onChanged?.();
              }}
            />
          )}
          {editing && task ? (
            <TaskEditPanel
              task={{ key: task.key, summary: task.title, description: task.description, flags: task.flags }}
              onClose={() => setEditing(false)}
              onLabelsChanged={() => {
                loadTask();
                onChanged?.();
              }}
              onSaved={() => {
                setEditing(false);
                loadTask();
                onChanged?.();
              }}
            />
          ) : (
            task && (
              <p data-testid="task-detail-description" className="whitespace-pre-wrap break-words text-sm text-slate-700 dark:text-slate-200">
                {task.description || <span className="italic text-slate-400">No description.</span>}
              </p>
            )
          )}

          {!editing && (task?.subtasks?.length > 0 || canAddSubtask) && (
            <div className="mt-4">
              <div className="mb-2 flex items-center justify-between gap-2">
                <h3 className="text-sm font-semibold uppercase tracking-wide text-slate-500 dark:text-slate-400">
                  Subtasks ({task?.subtasks?.length ?? 0})
                </h3>
                {canAddSubtask && !subtaskOpen && (
                  <button type="button" data-testid="task-detail-add-subtask" onClick={() => setSubtaskOpen(true)} className="rounded border px-2 py-0.5 text-sm">
                    Add subtask
                  </button>
                )}
              </div>
              {canAddSubtask && subtaskOpen && (
                <form data-testid="task-detail-subtask-form" onSubmit={createSubtask} className="mb-2 space-y-2">
                  <input
                    type="text"
                    aria-label="Subtask title"
                    maxLength={255}
                    autoFocus
                    value={subtaskTitle}
                    onChange={(ev) => setSubtaskTitle(ev.target.value)}
                    className="w-full rounded border border-slate-300 dark:border-slate-600 p-2 text-sm"
                  />
                  <textarea
                    aria-label="Subtask description"
                    rows={4}
                    value={subtaskDescription}
                    onChange={(ev) => setSubtaskDescription(ev.target.value)}
                    className="w-full rounded border border-slate-300 dark:border-slate-600 p-2 text-sm"
                  />
                  {subtaskError && (
                    <p role="alert" className="text-sm text-red-600 dark:text-red-400">
                      {subtaskError}
                    </p>
                  )}
                  <div className="flex gap-2">
                    <button
                      type="submit"
                      disabled={subtaskSaving || !subtaskTitle.trim() || !subtaskDescription.trim()}
                      className="rounded bg-green-600 px-3 py-1 text-sm text-white hover:bg-green-700 disabled:opacity-50 dark:bg-green-700 dark:hover:bg-green-600"
                    >
                      {subtaskSaving ? "Creating..." : "Create"}
                    </button>
                    <button type="button" onClick={closeSubtaskForm} className="rounded border px-3 py-1 text-sm">
                      Cancel
                    </button>
                  </div>
                </form>
              )}
              {task?.subtasks?.length > 0 && (
                <ul data-testid="task-detail-subtasks" className="space-y-1">
                  {task.subtasks.map((sub) => (
                    <li key={sub.key}>
                      <button type="button" data-testid="task-detail-subtask" onClick={() => onOpenTask?.(sub.key)}
                        className="flex w-full items-center gap-2 text-left text-sm text-sky-700 hover:underline dark:text-sky-400">
                        <span className={`min-w-0 truncate ${sub.done ? "line-through" : ""}`}>
                          <span className="font-semibold">{sub.key}</span> {sub.summary}
                        </span>
                        <span className={`shrink-0 rounded px-2 py-0.5 text-xs no-underline ${subtaskStatusClass(sub)}`}>
                          {subtaskStatusLabel(sub, config.mergeRequestedLabel)}
                        </span>
                      </button>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          )}

          {readOnly && !editing && <TaskPullRequests pullRequests={task?.pullRequests} />}

          {canEdit && task && !editing && (
            <TaskActions
              task={task}
              config={config}
              working={working}
              autoMergeBlocked={autoMergeBlocked}
              onDone={async () => {
                await Promise.all([loadTask(), loadConversation()]);
                onChanged?.();
              }}
            />
          )}

          <h3 className="mb-2 mt-5 text-sm font-semibold uppercase tracking-wide text-slate-500 dark:text-slate-400">
            Conversation ({comments.length})
          </h3>
          {comments.length === 0 && <p className="text-sm text-slate-500 dark:text-slate-400">No comments yet.</p>}
          <ul data-testid="task-chat" className="space-y-2">
            {comments.map((comment) => (
              <ChatMessage
                key={comment.id}
                comment={comment}
                repliedTo={comment.replyToId ? byId.get(comment.replyToId) : null}
                canReply={canEdit && comment.authorType === "Agent"}
                onReply={startReply}
              />
            ))}
          </ul>
          <div ref={chatEnd} />
        </div>

        <footer className="border-t border-slate-200 p-4 dark:border-slate-700">
          {readOnly ? (
            <p data-testid="task-detail-readonly" className="text-sm text-slate-500 dark:text-slate-400">
              Completed task (read-only).
            </p>
          ) : canEdit ? (
            <form onSubmit={send} data-testid="task-chat-form" className="space-y-2">
              {sparring && (
                <p data-testid="task-sparring-hint" className="text-xs text-sky-700 dark:text-sky-300">
                  {sparring.text}
                </p>
              )}
              {waitingForAnswer && !sparring && (
                <p className="text-xs text-yellow-700 dark:text-yellow-300">
                  The agent asked for clarification. Your comment is sent as the answer and the agent plans the task again.
                </p>
              )}
              {replyTo && (
                <div data-testid="chat-replying-to" className="flex items-center justify-between gap-2 rounded bg-slate-100 px-2 py-1 text-xs dark:bg-slate-700">
                  <span className="min-w-0 truncate">
                    Replying to <span className="font-semibold">{replyTo.author}</span>: {snippet(replyTo.body)}
                  </span>
                  <button type="button" aria-label="Cancel reply" onClick={() => setReplyTo(null)} className="px-1">
                    ×
                  </button>
                </div>
              )}
              <textarea
                ref={textArea}
                aria-label="Comment"
                rows={3}
                maxLength={MAX_COMMENT_LENGTH}
                value={text}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) send(e);
                }}
                placeholder={replyTo ? "Write your answer..." : "Write a comment..."}
                className="w-full rounded border border-slate-300 p-2 text-sm dark:border-slate-600 dark:bg-slate-900"
              />
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  {sparring ? (
                    <span data-testid="task-sparring-status" className="text-xs font-semibold text-sky-700 dark:text-sky-300">
                      Sparring
                    </span>
                  ) : (
                  <select
                    aria-label="Mode"
                    data-testid="task-chat-mode"
                    value={mode}
                    onChange={(e) => {
                      setMode(e.target.value);
                      try {
                        localStorage.setItem(MODE_STORAGE_KEY, e.target.value);
                      } catch {
                        // storage unavailable; keep the choice for this session only
                      }
                    }}
                    className="rounded border border-slate-300 p-1 text-xs dark:border-slate-600 dark:bg-slate-900"
                  >
                    {COMMENT_MODES.map((m) => (
                      <option key={m.value} value={m.value}>
                        {m.label}
                      </option>
                    ))}
                  </select>
                  )}
                  <span className="text-xs text-slate-500 dark:text-slate-400">Ctrl/⌘ + Enter to send</span>
                </div>
                {sparring?.canApprove && (
                  <button
                    type="button"
                    data-testid="task-approve-plan"
                    onClick={approvePlan}
                    disabled={approving}
                    className="rounded bg-emerald-600 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
                  >
                    {approving ? "Approving..." : "Approve Plan"}
                  </button>
                )}
                {!sparring && mode === "tech-discussion" && (
                  <button
                    type="button"
                    data-testid="task-create-tasks"
                    onClick={createTasks}
                    disabled={creatingTasks || createTasksRequested}
                    className="rounded border border-slate-400 px-3 py-1 text-sm font-semibold disabled:opacity-50"
                  >
                    {creatingTasks ? "Requesting..." : createTasksRequested ? "Tasks requested" : "Create AI tasks"}
                  </button>
                )}
                <button
                  type="submit"
                  data-testid="task-chat-send"
                  disabled={sending || !text.trim()}
                  className="rounded bg-slate-900 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50 dark:bg-sky-700"
                >
                  {sending ? "Sending..." : replyTo ? "Send answer" : "Send"}
                </button>
              </div>
              {notice && <p role="status" className="text-xs text-green-700 dark:text-green-400">{notice}</p>}
              {(sendError || planApproval.error) && (
                <p role="alert" className="text-xs text-red-600 dark:text-red-400">
                  {sendError || planApproval.error.message}
                </p>
              )}
            </form>
          ) : (
            <p className="text-sm text-slate-500 dark:text-slate-400">
              <button type="button" onClick={openLogin} className="font-semibold text-sky-700 underline dark:text-sky-400">
                Log in
              </button>{" "}
              to edit the task and write comments.
            </p>
          )}
        </footer>
      </section>
    </div>
  );
}
