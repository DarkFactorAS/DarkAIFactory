import { useCallback, useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { request } from "./TaskEditor.jsx";
import TaskEditPanel from "./TaskEditPanel.jsx";
import { JiraLink } from "./JiraIssues.jsx";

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

// One chat line: author, date/time and text. Agents on the left, people on the right, system notes centred.
function ChatMessage({ comment, repliedTo, canReply, onReply }) {
  if (comment.authorType === "System") {
    return (
      <li data-testid="chat-message" data-author-type="System" className="py-1 text-center text-xs text-slate-500 dark:text-slate-400">
        <span className="font-semibold">{comment.author}</span> · {formatCommentTime(comment.created)} · {comment.body}
      </li>
    );
  }

  const isUser = comment.authorType === "User";
  return (
    <li data-testid="chat-message" data-author-type={comment.authorType} className={`flex ${isUser ? "justify-end" : "justify-start"}`}>
      <div
        className={
          "max-w-[85%] rounded-lg px-3 py-2 text-sm shadow-sm " +
          (isUser
            ? "bg-sky-100 text-slate-900 dark:bg-sky-900/60 dark:text-slate-100"
            : "bg-slate-100 text-slate-900 dark:bg-slate-700 dark:text-slate-100")
        }
      >
        <div className="mb-1 flex flex-wrap items-baseline gap-x-2 text-xs">
          <span className="font-semibold">
            {isUser ? "" : "🤖 "}
            {comment.author}
          </span>
          <time dateTime={comment.created} className="text-slate-500 dark:text-slate-400">
            {formatCommentTime(comment.created)}
          </time>
        </div>
        {repliedTo && (
          <p
            data-testid="chat-reply-quote"
            className="mb-1 border-l-2 border-slate-400 pl-2 text-xs italic text-slate-600 dark:border-slate-500 dark:text-slate-300"
          >
            ↪ {repliedTo.author}: {snippet(repliedTo.body)}
          </p>
        )}
        <p className="whitespace-pre-wrap break-words">{comment.body}</p>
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
      </div>
    </li>
  );
}

// The task in a dialog: title and description (editable when logged in) and the conversation between people and the
// AI agents. Logged-in users can write comments and reply to an agent's comment; when the task waits for clarification
// the comment is the answer and the agent continues.
export default function TaskDetail({ taskKey, onClose, onChanged }) {
  const { canEdit, openLogin } = useAuth();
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
  const chatEnd = useRef(null);
  const textArea = useRef(null);
  const dialog = useRef(null);
  const lastCount = useRef(0);
  const path = encodeURIComponent(taskKey);

  const loadTask = useCallback(
    () =>
      request(`/api/agent-tasks/${path}`)
        .then((data) => {
          setTask(data);
          setError(null);
        })
        .catch((e) => setError(e.message)),
    [path],
  );
  const loadConversation = useCallback(
    () =>
      request(`/api/tasks/${path}/conversation`)
        .then((data) => setComments(Array.isArray(data) ? data : []))
        .catch((e) => setError(e.message)),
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

  useEffect(() => {
    dialog.current?.focus();
    const onKey = (e) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  const stepName = (config.steps ?? []).find((s) => s.key === task?.step)?.name ?? task?.step;
  const clarificationLabel = config.clarificationLabel ?? "aiagent-needs-clarification";
  const waitingForAnswer = (task?.flags ?? []).some((f) => String(f).toLowerCase() === clarificationLabel.toLowerCase());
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
        body: JSON.stringify({ text: body, replyToId: replyTo?.id ?? null }),
      });
      setText("");
      setReplyTo(null);
      if (result?.resumed) setNotice("Answer sent. The agent continues with the task.");
      await Promise.all([loadConversation(), loadTask()]);
      onChanged?.();
    } catch (e) {
      if (e.status === 401) openLogin?.();
      setSendError(e.message);
    } finally {
      setSending(false);
    }
  }

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 p-4"
      onMouseDown={(e) => e.target === e.currentTarget && onClose()}
    >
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
          {editing && task ? (
            <TaskEditPanel
              task={{ key: task.key, summary: task.title, description: task.description }}
              onClose={() => setEditing(false)}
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
          {canEdit ? (
            <form onSubmit={send} data-testid="task-chat-form" className="space-y-2">
              {waitingForAnswer && (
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
                <span className="text-xs text-slate-500 dark:text-slate-400">Ctrl/⌘ + Enter to send</span>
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
              {sendError && (
                <p role="alert" className="text-xs text-red-600 dark:text-red-400">
                  {sendError}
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
