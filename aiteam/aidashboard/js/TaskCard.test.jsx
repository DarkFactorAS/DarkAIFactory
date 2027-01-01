import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import TaskCard from "./TaskCard.jsx";
import { detailLevelLayout } from "./cardDetailLevel.js";

vi.mock("./auth.jsx", () => ({ useAuth: () => ({ canEdit: true }) }));

afterEach(cleanup);

function setup(level, extra = {}) {
  const task = { key: "DFAI-1", summary: "A fairly long summary text", description: "desc", labels: [], status: "In Progress", subtaskTotal: 0 };
  const onOpen = vi.fn();
  const onToggleExpand = vi.fn();
  const props = {
    task,
    items: [task],
    layout: detailLevelLayout(level),
    approvalLabels: { readyToMergeLabel: "ready", failureLabel: "fail", needsCloserLookLabel: "look", mergeRequestedLabel: "merge", approvalLabel: "approve" },
    cardLabels: [],
    workingCaps: new Map(),
    agentState: { agents: [], nowMs: 0 },
    actions: {
      subtaskOverrides: {}, toggleSubtasks: vi.fn(), mergeRequestedKeys: [], mergeBusy: null, mergeError: null,
      requestMerge: vi.fn(), approveBusy: null, approveError: null, requestApprove: vi.fn(),
    },
    waiting: { nowMs: 0, waitingAlertMinutes: 60 },
    onOpen,
    onToggleExpand,
    ...extra,
  };
  render(<ul><TaskCard {...props} /></ul>);
  return { onOpen, onToggleExpand };
}

describe("TaskCard expand/collapse", () => {
  it("small: title click expands", () => {
    const { onOpen, onToggleExpand } = setup("small");
    fireEvent.click(screen.getByTestId("ai-task-open"));
    expect(onToggleExpand).toHaveBeenCalledTimes(1);
    expect(onOpen).not.toHaveBeenCalled();
  });
  it("small: line background expands", () => {
    const { onToggleExpand } = setup("small");
    fireEvent.click(screen.getByTestId("ai-task-line"));
    expect(onToggleExpand).toHaveBeenCalledTimes(1);
  });
  it("small: key opens the dialog only", () => {
    const { onOpen, onToggleExpand } = setup("small");
    fireEvent.click(screen.getByTestId("ai-task-key"));
    expect(onOpen).toHaveBeenCalledWith("DFAI-1");
    expect(onToggleExpand).not.toHaveBeenCalled();
  });
  it("medium expanded: chevron collapses", () => {
    const { onToggleExpand } = setup("medium", { expanded: true });
    const btn = screen.getByTestId("ai-task-collapse");
    expect(btn.getAttribute("aria-label")).toBe("Collapse to small view");
    fireEvent.click(btn);
    expect(onToggleExpand).toHaveBeenCalledTimes(1);
  });
  it("medium expanded: first row background collapses, interactive parts do not", () => {
    const { onToggleExpand } = setup("medium", { expanded: true });
    const row = screen.getByTestId("ai-task-key").parentElement.parentElement;
    fireEvent.click(row);
    expect(onToggleExpand).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByTestId("ai-task-key"));
    fireEvent.click(screen.getByTestId("ai-task-chat-button"));
    fireEvent.click(screen.getByTestId("ai-task-status-badge"));
    expect(onToggleExpand).toHaveBeenCalledTimes(1);
  });
  it("medium expanded: summary opens the dialog", () => {
    const { onOpen, onToggleExpand } = setup("medium", { expanded: true });
    fireEvent.click(screen.getByTestId("ai-task-open"));
    expect(onOpen).toHaveBeenCalledWith("DFAI-1");
    expect(onToggleExpand).not.toHaveBeenCalled();
  });
  it("medium not expanded: no chevron", () => {
    setup("medium");
    expect(screen.queryByTestId("ai-task-collapse")).toBeNull();
  });
  it("small without onToggleExpand opens the dialog", () => {
    const { onOpen } = setup("small", { onToggleExpand: undefined });
    fireEvent.click(screen.getByTestId("ai-task-open"));
    expect(onOpen).toHaveBeenCalledWith("DFAI-1");
  });
});

describe("TaskCard queued badge", () => {
  const withQueue = (queuedBehind) => ({
    task: { key: "DFAI-1", summary: "S", description: "d", labels: [], status: "In Progress", subtaskTotal: 0, queuedBehind },
  });
  it("shows the badge with tooltip when queued", () => {
    setup("small", withQueue(["A-1", "A-2"]));
    const badge = screen.getByTestId("ai-task-queued-badge");
    expect(badge.textContent).toBe("Queued");
    expect(badge.getAttribute("title")).toBe("Queued behind A-1, A-2");
  });
  it("shows no badge when empty or missing", () => {
    setup("small", withQueue([]));
    expect(screen.queryByTestId("ai-task-queued-badge")).toBeNull();
    cleanup();
    setup("small", withQueue(undefined));
    expect(screen.queryByTestId("ai-task-queued-badge")).toBeNull();
  });
});
