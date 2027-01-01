// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const request = vi.hoisted(() => vi.fn());
vi.mock("./TaskEditor.jsx", () => ({ request }));
vi.mock("./agentApi.js", async (orig) => ({
  ...(await orig()),
  approveTask: vi.fn(), closeTask: vi.fn(), mergeTask: vi.fn(), moveTask: vi.fn(), retryTask: vi.fn(), startTask: vi.fn(), startTaskAnyway: vi.fn(), wontFixTask: vi.fn(),
}));
const auth = vi.hoisted(() => ({ canEdit: true, openLogin: vi.fn() }));
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));

import * as api from "./agentApi.js";
import { ToastProvider } from "./Toast.jsx";
import TaskDetail, { MergeButton, NeedsCloserLookBadge, ReviewStuckBadge, formatCommentTime, hasFlag } from "./TaskDetail.jsx";

let task;
let comments;
let config;
let routes;
beforeEach(() => {
  window.localStorage.clear();
  auth.canEdit = true;
  task = { key: "DF-1", title: "Title", description: "Desc", step: "InProgress", flags: [], subtasks: [] };
  comments = [];
  config = { steps: [{ key: "InProgress", name: "In progress" }, { key: "Backlog", name: "Backlog" }], jiraBaseUrl: "http://j" };
  routes = {};
  request.mockImplementation(async (url, opts) => {
    const handler = routes[`${opts?.method ?? "GET"} ${url}`];
    if (handler) return handler(opts);
    if (url === "/api/tasks/config") return config;
    if (url === "/api/agent-tasks/DF-1") return { ...task };
    if (url === "/api/tasks/DF-1/conversation") return comments;
    return {};
  });
  for (const k of ["approveTask", "closeTask", "mergeTask", "moveTask", "retryTask", "startTask", "startTaskAnyway", "wontFixTask"]) api[k].mockResolvedValue({});
});
afterEach(() => {
  cleanup();
  vi.clearAllMocks();
  vi.useRealTimers();
});

const renderDetail = async (props = {}) => {
  const onClose = vi.fn();
  const onChanged = vi.fn();
  const calls = [];
  onClose.mockImplementation(() => calls.push("close"));
  onChanged.mockImplementation(() => calls.push("changed"));
  const utils = render(
    <ToastProvider>
      <TaskDetail taskKey="DF-1" onClose={onClose} onChanged={onChanged} onOpenTask={props.onOpenTask} {...props} />
    </ToastProvider>,
  );
  await screen.findByTestId("task-detail-description");
  return { onClose, onChanged, calls, ...utils };
};

test("helpers and badges", () => {
  expect(hasFlag(["A-b"], "a-B")).toBe(true);
  expect(hasFlag(null, "x")).toBe(false);
  expect(formatCommentTime("garbage")).toBe("");
  expect(formatCommentTime("2024-01-02T03:04:00Z")).not.toBe("");
  render(<><NeedsCloserLookBadge /><ReviewStuckBadge /></>);
  expect(screen.getByTestId("ai-task-needs-closer-look-badge")).toBeTruthy();
  expect(screen.getByTestId("ai-task-review-stuck-badge")).toBeTruthy();
});

test("MergeButton variants", () => {
  const onMerge = vi.fn();
  const { rerender } = render(<MergeButton requested />);
  expect(screen.getByTestId("ai-task-merge-requested")).toBeTruthy();
  rerender(<MergeButton onMerge={onMerge} busy />);
  expect(screen.getByText("Requesting merge...")).toBeTruthy();
  rerender(<MergeButton onMerge={onMerge} needsCloserLook busy />);
  expect(screen.getByText("Requesting force merge...")).toBeTruthy();
  expect(screen.getByTestId("ai-task-closer-look-warning").title).toContain("no further reason");
  rerender(<MergeButton onMerge={onMerge} needsCloserLook autoMergeBlocked="CI red" />);
  expect(screen.getByTestId("ai-task-closer-look-warning").title).toContain("CI red");
  expect(screen.getByTestId("ai-task-auto-merge-blocked")).toBeTruthy();
  fireEvent.click(screen.getByText("Force Merge"));
  expect(onMerge).toHaveBeenCalled();
});

test("renders task, step name, jira link, subtasks and closes", async () => {
  task.jiraKey = "J-5";
  task.flags = ["aiagent-needs-clarification", "aiagent-review-stuck"];
  task.subtasks = [{ key: "DF-2", summary: "Sub", done: true, step: "Done" }, { key: "DF-3", summary: "Sub 2" }];
  const onOpenTask = vi.fn();
  const { onClose } = await renderDetail({ onOpenTask });
  await screen.findAllByText("In progress");
  expect(screen.getByTestId("jira-link")).toBeTruthy();
  expect(screen.getByTestId("task-detail-waiting")).toBeTruthy();
  expect(screen.getByTestId("ai-task-review-stuck-badge")).toBeTruthy();
  fireEvent.click(screen.getAllByTestId("task-detail-subtask")[0]);
  expect(onOpenTask).toHaveBeenCalledWith("DF-2");
  fireEvent.keyDown(window, { key: "Escape" });
  fireEvent.click(screen.getByLabelText("Close"));
  fireEvent.mouseDown(screen.getByTestId("task-detail").parentElement);
  fireEvent.mouseDown(screen.getByTestId("task-detail"));
  expect(onClose).toHaveBeenCalledTimes(3);
});

test("shows load errors and polls for updates", async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  request.mockImplementation(async (url) => {
    if (url === "/api/tasks/config") throw new Error("cfg");
    throw new Error("down");
  });
  render(<TaskDetail taskKey="DF-1" onClose={() => {}} />);
  await waitFor(() => expect(screen.getAllByRole("alert")[0].textContent).toContain("down"));
  const before = request.mock.calls.length;
  await act(async () => {
    vi.advanceTimersByTime(15500);
  });
  expect(request.mock.calls.length).toBeGreaterThan(before);
});

test("anonymous users see a login prompt and read-only users a notice", async () => {
  auth.canEdit = false;
  const { unmount } = await renderDetail();
  fireEvent.click(screen.getByText("Log in"));
  expect(auth.openLogin).toHaveBeenCalled();
  expect(screen.queryByTestId("task-detail-edit")).toBeNull();
  unmount();
  auth.canEdit = true;
  await renderDetail({ readOnly: true });
  expect(screen.getByTestId("task-detail-readonly")).toBeTruthy();
  expect(screen.queryByTestId("task-actions")).toBeNull();
});

test("conversation: roles, collapse, reply quote and reply flow", async () => {
  const long = Array.from({ length: 7 }, (_, i) => `line ${i}`).join("\n");
  comments = [
    { id: 1, author: "Agent", authorType: "Agent", body: "hello agent", created: "2024-01-01T10:00:00Z" },
    { id: 2, author: "Me", authorType: "User", body: "reply\nsecond", created: "2024-01-01T10:01:00Z", replyToId: 1 },
    { id: 3, author: "Sys", authorType: "System", body: "moved", created: "2024-01-01T10:02:00Z" },
    { id: 4, author: "Agent", authorType: "Agent", body: long, created: "2024-01-01T10:03:00Z" },
  ];
  await renderDetail();
  await screen.findAllByTestId("chat-message");
  expect(screen.getByTestId("chat-reply-quote").textContent).toContain("Agent: hello agent");
  expect(screen.getByTestId("chat-collapsed-preview").textContent).toBe("line 0");
  fireEvent.click(screen.getAllByTestId("chat-toggle").at(-1));
  expect(screen.getAllByTestId("chat-reply-button")).toHaveLength(2);
  fireEvent.click(screen.getAllByTestId("chat-reply-button")[0]);
  expect(screen.getByTestId("chat-replying-to")).toBeTruthy();
  fireEvent.change(screen.getByLabelText("Comment"), { target: { value: "answer" } });
  routes["POST /api/tasks/DF-1/comments"] = () => ({ resumed: true });
  fireEvent.click(screen.getByText("Send answer"));
  await screen.findByText("Answer sent. The agent continues with the task.");
  const call = request.mock.calls.find(([u, o]) => o?.method === "POST");
  expect(JSON.parse(call[1].body)).toEqual({ text: "answer", replyToId: 1, mode: "quick-task" });
  fireEvent.click(screen.getByLabelText("Comment")); // no-op
});

test("cancel reply, ctrl+enter, mode persistence and send errors", async () => {
  comments = [{ id: 1, author: "Agent", authorType: "Agent", body: "q", created: "2024-01-01T10:00:00Z" }];
  const { onChanged } = await renderDetail();
  fireEvent.click(await screen.findByTestId("chat-reply-button"));
  fireEvent.click(screen.getByLabelText("Cancel reply"));
  expect(screen.queryByTestId("chat-replying-to")).toBeNull();
  fireEvent.change(screen.getByLabelText("Mode"), { target: { value: "tech-discussion" } });
  expect(window.localStorage.getItem("aiagent.composer.mode")).toBe("tech-discussion");
  const area = screen.getByLabelText("Comment");
  fireEvent.keyDown(area, { key: "Enter", ctrlKey: true }); // empty: ignored
  fireEvent.change(area, { target: { value: "hi" } });
  fireEvent.keyDown(area, { key: "a" });
  fireEvent.keyDown(area, { key: "Enter", metaKey: true });
  await waitFor(() => expect(onChanged).toHaveBeenCalled());
  const err = Object.assign(new Error("denied"), { status: 401 });
  routes["POST /api/tasks/DF-1/comments"] = () => { throw err; };
  fireEvent.change(area, { target: { value: "again" } });
  fireEvent.click(screen.getByTestId("task-chat-send"));
  expect((await screen.findByRole("alert")).textContent).toBe("denied");
  expect(auth.openLogin).toHaveBeenCalled();
});

test("tech discussion: create AI tasks, errors, requested state", async () => {
  window.localStorage.setItem("aiagent.composer.mode", "tech-discussion");
  const { onChanged } = await renderDetail();
  fireEvent.click(screen.getByTestId("task-create-tasks"));
  await screen.findByText(/Create AI tasks requested/);
  expect(onChanged).toHaveBeenCalled();
  routes["POST /api/tasks/DF-1/create-tasks"] = () => { throw Object.assign(new Error("nope"), { status: 401 }); };
  fireEvent.click(screen.getByTestId("task-create-tasks"));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
  cleanup();
  task.flags = ["aiagent-create-tasks"];
  await renderDetail();
  expect(screen.getByText("Tasks requested").closest("button").disabled).toBe(true);
});

test("sparring: hint, approve plan and errors", async () => {
  task.flags = ["aiagent-sparring", "aiagent-sparring-ready"];
  await renderDetail();
  expect(screen.getByTestId("task-sparring-hint")).toBeTruthy();
  expect(screen.getByTestId("task-sparring-status")).toBeTruthy();
  fireEvent.click(screen.getByTestId("task-approve-plan"));
  await screen.findByText("Plan approved. The Tech lead creates the sub-tasks.");
  routes["POST /api/tasks/DF-1/approve-plan"] = () => { throw Object.assign(new Error("bad"), { status: 401 }); };
  fireEvent.click(screen.getByTestId("task-approve-plan"));
  expect((await screen.findByRole("alert")).textContent).toBe("bad");
  fireEvent.change(screen.getByLabelText("Comment"), { target: { value: "c" } });
  fireEvent.click(screen.getByTestId("task-chat-send"));
  await waitFor(() => expect(request.mock.calls.some(([u, o]) => u.endsWith("/comments") && JSON.parse(o.body).mode === "tech-discussion")).toBe(true));
});

test("clarification hint is shown", async () => {
  task.flags = ["AIAGENT-NEEDS-CLARIFICATION"];
  await renderDetail();
  expect(screen.getByText(/asked for clarification/)).toBeTruthy();
});

test("edit panel opens and closes", async () => {
  task.flags = ["lbl"];
  const { onChanged } = await renderDetail();
  fireEvent.click(screen.getByTestId("task-detail-edit"));
  expect(screen.getByTestId("ai-task-edit-form")).toBeTruthy();
  fireEvent.click(screen.getByTestId("ai-task-edit-remove-label-lbl"));
  await waitFor(() => expect(onChanged).toHaveBeenCalled());
  fireEvent.submit(screen.getByTestId("ai-task-edit-form"));
  await waitFor(() => expect(screen.queryByTestId("ai-task-edit-form")).toBeNull());
  fireEvent.click(screen.getByTestId("task-detail-edit"));
  fireEvent.click(screen.getByText("Cancel"));
  expect(screen.queryByTestId("ai-task-edit-form")).toBeNull();
});

test("task actions: move, start, approve, wontfix, working", async () => {
  task.step = "Backlog";
  task.flags = ["aiagent-awaiting-approval"];
  const { onChanged } = await renderDetail();
  fireEvent.change(await screen.findByTestId("ai-task-move-select"), { target: { value: "InProgress" } });
  await waitFor(() => expect(api.moveTask).toHaveBeenCalledWith("DF-1", "InProgress"));
  fireEvent.click(screen.getByTestId("ai-task-start-button"));
  await waitFor(() => expect(api.startTask).toHaveBeenCalled());
  fireEvent.click(screen.getByTestId("ai-task-approve-button"));
  await waitFor(() => expect(api.approveTask).toHaveBeenCalled());
  expect(onChanged).toHaveBeenCalled();
  const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
  fireEvent.click(screen.getByTestId("ai-task-wontfix-button"));
  expect(api.wontFixTask).not.toHaveBeenCalled();
  fireEvent.click(screen.getByTestId("ai-task-wontfix-button"));
  await waitFor(() => expect(api.wontFixTask).toHaveBeenCalledWith("DF-1"));
  confirm.mockRestore();
  api.startTask.mockRejectedValueOnce(new Error(""));
  fireEvent.click(screen.getByTestId("ai-task-start-button"));
  expect((await screen.findAllByRole("alert")).some((a) => a.textContent === "start failed")).toBe(true);
});

test("task actions: failed retry/close and working hint", async () => {
  task.flags = ["aiagent-failed"];
  await renderDetail({ working: true });
  expect(screen.getByText("An agent is working on this task.")).toBeTruthy();
  expect(screen.queryByTestId("ai-task-wontfix-button")).toBeNull();
  fireEvent.click(await screen.findByTestId("ai-task-retry-button"));
  await waitFor(() => expect(api.retryTask).toHaveBeenCalled());
  fireEvent.click(screen.getByTestId("ai-task-close-button"));
  await waitFor(() => expect(api.closeTask).toHaveBeenCalled());
});

test("merge flow: requested state clears after refresh without the label", async () => {
  task.flags = ["aiagent-ready-to-merge"];
  await renderDetail({ autoMergeBlocked: "CI" });
  fireEvent.click(await screen.findByTestId("ai-task-merge-button"));
  await waitFor(() => expect(api.mergeTask).toHaveBeenCalledWith("DF-1"));
  // after reload the task object is new and has no merge-requested label -> button returns
  await screen.findByTestId("ai-task-merge-button");
});

test("merge requested label shows requested text and clears when removed", async () => {
  task.flags = ["aiagent-ready-to-merge", "aiagent-merge-requested"];
  vi.useFakeTimers({ shouldAdvanceTime: true });
  await renderDetail();
  await screen.findByTestId("ai-task-merge-requested");
  task = { ...task, flags: ["aiagent-ready-to-merge"] };
  await act(async () => {
    vi.advanceTimersByTime(15500);
  });
  await screen.findByTestId("ai-task-merge-button");
});

test("merge failure shows error; closer look hint", async () => {
  task.flags = ["aiagent-ready-to-merge", "aiagent-needs-closer-look"];
  api.mergeTask.mockRejectedValueOnce(new Error("merge bad"));
  await renderDetail();
  fireEvent.click(await screen.findByTestId("ai-task-force-merge-button"));
  expect((await screen.findAllByRole("alert")).some((a) => a.textContent === "merge bad")).toBe(true);
});

test("switching tasks resets state; stale responses are ignored", async () => {
  const { rerender } = await renderDetail();
  task = { ...task, key: "DF-9", title: "Other", description: "" };
  request.mockImplementation(async (url) => (url === "/api/agent-tasks/DF-9" ? task : url === "/api/tasks/config" ? config : url.endsWith("conversation") ? { notAnArray: true } : {}));
  rerender(<TaskDetail taskKey="DF-9" onClose={() => {}} />);
  await screen.findByText("No description.");
  expect(screen.getByText("No comments yet.")).toBeTruthy();
});

test("chat links: agent, system, reply quote, collapsed preview and toggle", async () => {
  const url = "https://github.com/DarkFactorAS/DarkAIFactory/pull/632";
  const long = ["see https://example.com/x", ...Array.from({ length: 6 }, (_, i) => `line ${i}`)].join("\n");
  comments = [
    { id: 1, author: "reviewer", authorType: "Agent", body: `Created pull request #632 (${url})`, created: "2024-01-01T10:00:00Z" },
    { id: 2, author: "Sys", authorType: "System", body: "moved https://example.com/sys", created: "2024-01-01T10:01:00Z" },
    { id: 3, author: "Me", authorType: "User", body: "ok", created: "2024-01-01T10:02:00Z", replyToId: 2 },
    { id: 4, author: "Agent", authorType: "Agent", body: long, created: "2024-01-01T10:03:00Z" },
  ];
  await renderDetail();
  await screen.findAllByTestId("chat-message");
  const link = screen.getAllByRole("link").find((a) => a.getAttribute("href") === url);
  expect(link.textContent).toBe(url);
  expect(link.getAttribute("target")).toBe("_blank");
  expect(link.getAttribute("rel")).toBe("noopener noreferrer");
  expect(screen.getAllByRole("link").some((a) => a.getAttribute("href") === "https://example.com/sys")).toBe(true);
  expect(screen.getByTestId("chat-reply-quote").querySelector("a")).toBeTruthy();
  const preview = screen.getByTestId("chat-collapsed-preview");
  expect(preview.querySelector("a")).toBeNull();
  const msg = preview.closest("[data-collapsed]");
  const before = msg.getAttribute("data-collapsed");
  fireEvent.click(link);
  expect(msg.getAttribute("data-collapsed")).toBe(before);
});

const sha = "0123456789abcdef0123456789abcdef01234567";
const pr1 = { prNumber: 5, prUrl: "https://github.com/o/r/pull/5", repositoryUrl: "https://github.com/o/r", repositoryName: "o/r", mergeCommitSha: sha, commitUrl: `https://github.com/o/r/commit/${sha}`, state: "Merged" };
const pr2 = { prNumber: 7, prUrl: "https://github.com/o/r/pull/7", repositoryUrl: "https://github.com/o/r", repositoryName: "o/r", mergeCommitSha: null, commitUrl: null, state: "Open" };

test("readOnly shows pull requests with merge commit", async () => {
  task.pullRequests = [pr1, pr2];
  await renderDetail({ readOnly: true });
  const rows = screen.getAllByTestId("task-detail-pull-request");
  expect(rows).toHaveLength(2);
  expect(rows[0].textContent).toContain("#5");
  expect(rows[1].textContent).toContain("#7");
  const commit = screen.getByTestId("task-detail-merge-commit");
  expect(commit.textContent).toBe("0123456");
  expect(commit.getAttribute("href")).toBe(pr1.commitUrl);
  expect(commit.getAttribute("title")).toBe(sha);
  const repo = screen.getAllByText("o/r")[0];
  expect(repo.getAttribute("href")).toBe("https://github.com/o/r");
  expect(repo.getAttribute("target")).toBe("_blank");
  const prLink = screen.getByText("#5");
  expect(prLink.getAttribute("href")).toBe(pr1.prUrl);
  expect(prLink.getAttribute("target")).toBe("_blank");
});

test("pull request with null links renders plain text", async () => {
  task.pullRequests = [{ ...pr2, prUrl: null, repositoryUrl: null }];
  await renderDetail({ readOnly: true });
  const row = screen.getByTestId("task-detail-pull-request");
  expect(row.querySelector("a")).toBeNull();
  expect(row.textContent).toContain("o/r");
  expect(row.textContent).toContain("#7");
});

test("no pull request section when empty, missing or not readOnly", async () => {
  task.pullRequests = [];
  const a = await renderDetail({ readOnly: true });
  expect(screen.queryByTestId("task-detail-pull-requests")).toBeNull();
  a.unmount();
  delete task.pullRequests;
  const b = await renderDetail({ readOnly: true });
  expect(screen.queryByTestId("task-detail-pull-requests")).toBeNull();
  b.unmount();
  task.pullRequests = [pr1];
  await renderDetail({ readOnly: false });
  expect(screen.queryByTestId("task-detail-pull-requests")).toBeNull();
});

const send = (value = "hello") => {
  fireEvent.change(screen.getByLabelText("Comment"), { target: { value } });
  fireEvent.click(screen.getByTestId("task-chat-send"));
};

test("successful send closes the dialog after onChanged and shows a toast", async () => {
  const { onClose, onChanged, calls } = await renderDetail();
  send();
  expect((await screen.findByTestId("toast")).textContent).toBe("Comment sent.");
  expect(onChanged).toHaveBeenCalledTimes(1);
  expect(onClose).toHaveBeenCalledTimes(1);
  expect(calls).toEqual(["changed", "close"]);
});

test("a resumed send shows the answer toast and closes", async () => {
  routes["POST /api/tasks/DF-1/comments"] = () => ({ resumed: true });
  const { onClose } = await renderDetail();
  send();
  expect((await screen.findByTestId("toast")).textContent).toBe("Answer sent. The agent continues with the task.");
  expect(onClose).toHaveBeenCalledTimes(1);
});

test("sparring send closes after onChanged", async () => {
  task.flags = ["aiagent-sparring"];
  const { onClose, calls } = await renderDetail();
  send();
  await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
  expect(calls).toEqual(["changed", "close"]);
});

test("ctrl+enter sends and closes", async () => {
  const { onClose } = await renderDetail();
  const area = screen.getByLabelText("Comment");
  fireEvent.change(area, { target: { value: "hi" } });
  fireEvent.keyDown(area, { key: "Enter", ctrlKey: true });
  await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
});

test("approve plan closes after onChanged and shows a toast", async () => {
  task.flags = ["aiagent-sparring", "aiagent-sparring-ready"];
  const { onClose, calls } = await renderDetail();
  fireEvent.click(screen.getByTestId("task-approve-plan"));
  expect((await screen.findByTestId("toast")).textContent).toBe("Plan approved. The Tech lead creates the sub-tasks.");
  expect(onClose).toHaveBeenCalledTimes(1);
  expect(calls).toEqual(["changed", "close"]);
});

test("create AI tasks closes after onChanged and shows a toast", async () => {
  window.localStorage.setItem("aiagent.composer.mode", "tech-discussion");
  const { onClose, calls } = await renderDetail();
  fireEvent.click(screen.getByTestId("task-create-tasks"));
  expect((await screen.findByTestId("toast")).textContent).toBe("Create AI tasks requested. The Tech lead creates the tasks from the discussion.");
  expect(onClose).toHaveBeenCalledTimes(1);
  expect(calls).toEqual(["changed", "close"]);
});

test("failed send keeps the dialog open and the text", async () => {
  routes["POST /api/tasks/DF-1/comments"] = () => { throw Object.assign(new Error("boom"), { status: 500 }); };
  const { onClose } = await renderDetail();
  send("keep me");
  expect((await screen.findByRole("alert")).textContent).toBe("boom");
  expect(onClose).not.toHaveBeenCalled();
  expect(screen.queryByTestId("toast")).toBeNull();
  expect(screen.getByLabelText("Comment").value).toBe("keep me");
});

test("failed approve plan keeps the dialog open", async () => {
  task.flags = ["aiagent-sparring", "aiagent-sparring-ready"];
  routes["POST /api/tasks/DF-1/approve-plan"] = () => { throw Object.assign(new Error("bad"), { status: 500 }); };
  const { onClose } = await renderDetail();
  fireEvent.click(screen.getByTestId("task-approve-plan"));
  expect((await screen.findByRole("alert")).textContent).toBe("bad");
  expect(onClose).not.toHaveBeenCalled();
});

test("send failing with 401 opens login and keeps the dialog open", async () => {
  routes["POST /api/tasks/DF-1/comments"] = () => { throw Object.assign(new Error("denied"), { status: 401 }); };
  const { onClose } = await renderDetail();
  send();
  await screen.findByRole("alert");
  expect(auth.openLogin).toHaveBeenCalled();
  expect(onClose).not.toHaveBeenCalled();
});

const openSubtaskForm = () => fireEvent.click(screen.getByTestId("task-detail-add-subtask"));
const fillSubtask = (title, description) => {
  fireEvent.change(screen.getByLabelText("Subtask title"), { target: { value: title } });
  fireEvent.change(screen.getByLabelText("Subtask description"), { target: { value: description } });
};

test("add subtask button shows for a local parent without subtasks", async () => {
  await renderDetail();
  expect(screen.getByTestId("task-detail-add-subtask").textContent).toBe("Add subtask");
  expect(screen.getByText("Subtasks (0)")).toBeTruthy();
  expect(screen.queryByTestId("task-detail-subtasks")).toBeNull();
});

test("add subtask button is hidden when not allowed", async () => {
  auth.canEdit = false;
  await renderDetail();
  expect(screen.queryByTestId("task-detail-add-subtask")).toBeNull();
  cleanup();
  auth.canEdit = true;
  await renderDetail({ readOnly: true });
  expect(screen.queryByTestId("task-detail-add-subtask")).toBeNull();
  cleanup();
  task.issueType = "Sub-task";
  await renderDetail();
  expect(screen.queryByTestId("task-detail-add-subtask")).toBeNull();
});

test("add subtask button shows for a Jira-linked parent", async () => {
  task.jiraKey = "J-1";
  await renderDetail();
  expect(screen.getByTestId("task-detail-add-subtask")).toBeTruthy();
  openSubtaskForm();
  expect(screen.getByLabelText("Subtask title")).toBeTruthy();
  expect(screen.getByText("Create")).toBeTruthy();
});

test("add subtask button stays hidden for a Jira-linked Sub-task", async () => {
  task.jiraKey = "J-1";
  task.issueType = "Sub-task";
  await renderDetail();
  expect(screen.queryByTestId("task-detail-add-subtask")).toBeNull();
});

test("creating a subtask posts trimmed input, reloads and keeps the dialog open", async () => {
  routes["POST /api/agent-tasks/DF-1/subtasks"] = () => ({ key: "DF-2" });
  const { onClose, onChanged } = await renderDetail();
  openSubtaskForm();
  expect(screen.queryByTestId("task-detail-add-subtask")).toBeNull();
  fillSubtask("  New sub  ", "  Do it  ");
  const loadsBefore = request.mock.calls.filter(([u]) => u === "/api/agent-tasks/DF-1").length;
  fireEvent.click(screen.getByText("Create"));
  expect((await screen.findByTestId("toast")).textContent).toBe("Subtask created. It starts in Backlog.");
  expect(request).toHaveBeenCalledWith("/api/agent-tasks/DF-1/subtasks", { method: "POST", body: JSON.stringify({ title: "New sub", description: "Do it" }) });
  expect(request.mock.calls.filter(([u]) => u === "/api/agent-tasks/DF-1").length).toBe(loadsBefore + 1);
  expect(onChanged).toHaveBeenCalledTimes(1);
  expect(onClose).not.toHaveBeenCalled();
  expect(screen.queryByTestId("task-detail-subtask-form")).toBeNull();
});

test("create subtask is disabled for blank title or description", async () => {
  await renderDetail();
  openSubtaskForm();
  const create = screen.getByText("Create");
  expect(create.disabled).toBe(true);
  fillSubtask("T", "   ");
  expect(create.disabled).toBe(true);
  fillSubtask("  ", "D");
  expect(create.disabled).toBe(true);
  fillSubtask("T", "D");
  expect(create.disabled).toBe(false);
});

test("subtask error keeps the form open and 401 opens login", async () => {
  routes["POST /api/agent-tasks/DF-1/subtasks"] = () => { throw Object.assign(new Error("bad input"), { status: 400 }); };
  await renderDetail();
  openSubtaskForm();
  fillSubtask("T", "D");
  fireEvent.click(screen.getByText("Create"));
  expect((await screen.findByRole("alert")).textContent).toBe("bad input");
  expect(screen.getByLabelText("Subtask title").value).toBe("T");
  expect(auth.openLogin).not.toHaveBeenCalled();
  routes["POST /api/agent-tasks/DF-1/subtasks"] = () => { throw Object.assign(new Error("denied"), { status: 401 }); };
  fireEvent.click(screen.getByText("Create"));
  await waitFor(() => expect(screen.getByRole("alert").textContent).toBe("denied"));
  expect(auth.openLogin).toHaveBeenCalled();
});

test("cancel closes the subtask form without a request", async () => {
  await renderDetail();
  openSubtaskForm();
  fillSubtask("T", "D");
  const before = request.mock.calls.length;
  fireEvent.click(screen.getByText("Cancel"));
  expect(screen.queryByTestId("task-detail-subtask-form")).toBeNull();
  expect(request.mock.calls.length).toBe(before);
  openSubtaskForm();
  expect(screen.getByLabelText("Subtask title").value).toBe("");
});

test("approve plan with running tasks opens the dialog; Queue posts mode queue", async () => {
  task.flags = ["aiagent-sparring", "aiagent-sparring-ready"];
  routes["GET /api/tasks/DF-1/approval-conflicts"] = () => ({ running: [{ key: "DF-9", title: "Other", stepName: "Build" }] });
  let body;
  routes["POST /api/tasks/DF-1/approve-plan"] = (opts) => { body = opts?.body; return {}; };
  await renderDetail();
  fireEvent.click(screen.getByTestId("task-approve-plan"));
  fireEvent.click(await screen.findByTestId("approval-queue"));
  await screen.findByText("Plan approved. The Tech lead creates the sub-tasks.");
  expect(JSON.parse(body)).toEqual({ mode: "queue" });
});

test("approve with running tasks: Cancel sends nothing, Run now sends run", async () => {
  task.step = "Backlog";
  task.flags = ["aiagent-awaiting-approval"];
  routes["GET /api/tasks/DF-1/approval-conflicts"] = () => ({ running: [{ key: "DF-9", title: "Other", stepName: "Build" }] });
  await renderDetail();
  fireEvent.click(await screen.findByTestId("ai-task-approve-button"));
  fireEvent.click(await screen.findByTestId("approval-cancel"));
  expect(api.approveTask).not.toHaveBeenCalled();
  fireEvent.click(screen.getByTestId("ai-task-approve-button"));
  fireEvent.click(await screen.findByTestId("approval-run-now"));
  await waitFor(() => expect(api.approveTask).toHaveBeenCalledWith("DF-1", "run"));
});

test("queued task shows the line and Start task anyway reloads", async () => {
  task.queuedBehind = ["A-1", "A-2"];
  const { onChanged } = await renderDetail();
  expect((await screen.findByTestId("task-queued-line")).textContent).toBe("Queued behind A-1, A-2");
  api.startTaskAnyway.mockImplementationOnce(async () => { task.queuedBehind = []; return {}; });
  fireEvent.click(screen.getByTestId("task-start-anyway"));
  await waitFor(() => expect(api.startTaskAnyway).toHaveBeenCalledWith("DF-1"));
  await waitFor(() => expect(screen.queryByTestId("task-queued-line")).toBeNull());
  expect(screen.queryByTestId("task-start-anyway")).toBeNull();
  expect(onChanged).toHaveBeenCalled();
});

test("Start task anyway shows errors", async () => {
  task.queuedBehind = ["A-1"];
  await renderDetail();
  api.startTaskAnyway.mockRejectedValueOnce(new Error("nope"));
  fireEvent.click(await screen.findByTestId("task-start-anyway"));
  expect((await screen.findByRole("alert")).textContent).toContain("nope");
});

test("readOnly hides Start task anyway; no queue means no line", async () => {
  task.queuedBehind = ["A-1"];
  await renderDetail({ readOnly: true });
  expect(await screen.findByTestId("task-queued-line")).toBeTruthy();
  expect(screen.queryByTestId("task-start-anyway")).toBeNull();
  cleanup();
  task.queuedBehind = [];
  await renderDetail();
  expect(screen.queryByTestId("task-queued-line")).toBeNull();
});

test("manual blockers are shown without a button", async () => {
  task.queuedBehind = [];
  task.manualBlockers = ["A-3"];
  await renderDetail();
  expect((await screen.findByTestId("task-manual-blocked-line")).textContent).toBe("Still blocked by A-3 (manual)");
  expect(screen.queryByTestId("task-start-anyway")).toBeNull();
});
