import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { apiFetch } from "./auth.jsx";
import { NewTaskBar } from "./TaskEditor.jsx";

const speech = vi.hoisted(() => ({ stop: vi.fn(), start: vi.fn() }));
// Response of POST /api/agent-tasks; each test sets its own.
const api = vi.hoisted(() => ({ postResponse: { ok: true, status: 201, json: async () => ({}) } }));

vi.mock("./auth.jsx", () => ({
  useAuth: () => ({ canEdit: true, openLogin: vi.fn() }),
  apiFetch: vi.fn(async (url) =>
    url === "/api/agent-tasks"
      ? api.postResponse
      : {
          ok: true,
          status: 200,
          json: async () => ({ projectKeys: ["DFAI", "OPS"], projectKey: "DFAI" }),
        },
  ),
}));
vi.mock("./useProjectSelection.jsx", () => ({ useProjectSelection: () => ({ selected: [] }) }));
vi.mock("./speech.js", async () => {
  const { useState } = await import("react");
  return {
    useWebSpeech: () => {
      const [listening, setListening] = useState(false);
      return {
        listening,
        interim: "",
        error: null,
        start: () => {
          speech.start();
          setListening(true);
        },
        stop: () => {
          speech.stop();
          setListening(false);
        },
      };
    },
    useSpeechLanguage: () => "en-US",
    webSpeechSupported: true,
  };
});

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
  window.localStorage.clear();
  api.postResponse = { ok: true, status: 201, json: async () => ({}) };
});

const open = () => fireEvent.click(screen.getByTestId("new-task-bar"));

it("is collapsed by default", () => {
  render(<NewTaskBar />);
  expect(screen.queryByLabelText("Title")).toBeNull();
});

it("opens on a click on the bar and focuses Title", () => {
  render(<NewTaskBar />);
  open();
  expect(screen.getByLabelText("Description")).toBeTruthy();
  expect(document.activeElement).toBe(screen.getByLabelText("Title"));
});

it("collapses via the chevron but not on a click in the Description", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.click(screen.getByLabelText("Description"));
  expect(screen.getByLabelText("Title")).toBeTruthy();
  fireEvent.click(screen.getByTestId("description-expand-toggle"));
  expect(screen.queryByLabelText("Title")).toBeNull();
});

it("collapses on a click on the header while expanded", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.click(screen.getByTestId("new-task-header"));
  expect(screen.queryByLabelText("Title")).toBeNull();
  fireEvent.click(screen.getByTestId("new-task-header"));
  expect(document.activeElement).toBe(screen.getByLabelText("Title"));
});

it("stays expanded on a mic click and on a click in the voice overlay", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.click(screen.getByTestId("mic-button"));
  expect(speech.start).toHaveBeenCalled();
  expect(screen.getByLabelText("Title")).toBeTruthy();
  fireEvent.click(screen.getByTestId("voice-overlay"));
  expect(screen.getByLabelText("Title")).toBeTruthy();
});

it("opens the form and the voice overlay when the mic starts", () => {
  render(<NewTaskBar />);
  fireEvent.click(screen.getByTestId("mic-button"));
  expect(speech.start).toHaveBeenCalled();
  expect(screen.getByLabelText("Title")).toBeTruthy();
  expect(screen.getByRole("dialog", { name: "Listening" })).toBeTruthy();
});

it("stops speech on Space in the Description while the overlay is open", () => {
  render(<NewTaskBar />);
  fireEvent.click(screen.getByTestId("mic-button"));
  const description = screen.getByLabelText("Description");
  description.focus();
  const notPrevented = fireEvent.keyDown(description, { key: " ", code: "Space" });
  expect(speech.stop).toHaveBeenCalledTimes(1);
  expect(notPrevented).toBe(false);
});

it("lays out the footer with the hint before the create button", () => {
  render(<NewTaskBar />);
  open();
  const footer = screen.getByTestId("create-task-footer");
  const hint = screen.getByTestId("create-task-hint");
  const button = screen.getByTestId("create-task-button");
  expect(screen.getByLabelText("Description").compareDocumentPosition(footer) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(footer.contains(hint) && footer.contains(button)).toBe(true);
  expect(hint.textContent).toBe("⌘↵ to create");
  expect(hint.compareDocumentPosition(button) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

const postCalls = () => apiFetch.mock.calls.filter(([url]) => url === "/api/agent-tasks");

async function fillForm({ mode = "task", project = "OPS" } = {}) {
  open();
  await screen.findByTestId("task-project-select");
  fireEvent.change(screen.getByTestId("new-task-mode"), { target: { value: mode } });
  fireEvent.change(screen.getByTestId("task-project-select"), { target: { value: project } });
  fireEvent.change(screen.getByLabelText("Title"), { target: { value: "  Fix login  " } });
  fireEvent.change(screen.getByLabelText("Description"), { target: { value: "The login page crashes" } });
}

it("posts the selected mode and project on submit and shows the success state", async () => {
  const onCreated = vi.fn();
  render(<NewTaskBar onCreated={onCreated} />);
  await fillForm({ mode: "task", project: "OPS" });
  fireEvent.click(screen.getByTestId("create-task-button"));

  expect(await screen.findByRole("status")).toHaveProperty("textContent", "Created “Fix login”.");
  expect(postCalls()).toHaveLength(1);
  const [, options] = postCalls()[0];
  expect(options.method).toBe("POST");
  expect(JSON.parse(options.body)).toEqual({
    projectKey: "OPS",
    title: "  Fix login  ",
    description: "The login page crashes",
    mode: "task",
  });
  expect(onCreated).toHaveBeenCalledTimes(1);
  expect(screen.getByLabelText("Title").value).toBe("");
  expect(screen.getByLabelText("Description").value).toBe("");
  expect(screen.queryByRole("alert")).toBeNull();
});

it.each([
  ["Ctrl", { ctrlKey: true }],
  ["Cmd", { metaKey: true }],
])("submits a sparring task on %s+Enter", async (_, modifier) => {
  render(<NewTaskBar />);
  await fillForm({ mode: "sparring", project: "DFAI" });
  fireEvent.keyDown(screen.getByLabelText("Description"), { key: "Enter", ...modifier });

  const status = await screen.findByRole("status");
  expect(status.textContent).toContain("Started sparring on “Fix login”.");
  expect(JSON.parse(postCalls()[0][1].body)).toMatchObject({ projectKey: "DFAI", mode: "sparring" });
});

it("does not submit on a plain Enter", async () => {
  render(<NewTaskBar />);
  await fillForm();
  fireEvent.keyDown(screen.getByLabelText("Title"), { key: "Enter" });
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  expect(postCalls()).toHaveLength(0);
});

it("shows the server error and keeps the input when the request fails", async () => {
  api.postResponse = { ok: false, status: 400, json: async () => ({ error: "Unknown project" }) };
  const onCreated = vi.fn();
  render(<NewTaskBar onCreated={onCreated} />);
  await fillForm();
  fireEvent.click(screen.getByTestId("create-task-button"));

  expect((await screen.findByRole("alert")).textContent).toBe("Unknown project");
  expect(postCalls()).toHaveLength(1);
  expect(onCreated).not.toHaveBeenCalled();
  expect(screen.queryByRole("status")).toBeNull();
  expect(screen.getByLabelText("Title").value).toBe("  Fix login  ");
  expect(screen.getByLabelText("Description").value).toBe("The login page crashes");
  expect(screen.getByTestId("create-task-button").disabled).toBe(false);
});

it("collapses on a click on the mic-control area while expanded", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.click(screen.getByTestId("mic-control"));
  expect(screen.queryByLabelText("Title")).toBeNull();
});

it("shows the sky outline only while the header is hovered when open", () => {
  render(<NewTaskBar />);
  open();
  const bar = screen.getByTestId("new-task-bar");
  fireEvent.mouseEnter(screen.getByTestId("new-task-header"));
  expect(bar.className).toContain("border-sky-400");
  fireEvent.mouseLeave(screen.getByTestId("new-task-header"));
  expect(bar.className).not.toContain("border-sky-400");
});

it("does not show the outline when hovering the Description field", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.mouseEnter(screen.getByLabelText("Description"));
  expect(screen.getByTestId("new-task-bar").className).not.toContain("border-sky-400");
});

it("clears the hover outline when the bar collapses and reopens", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.mouseEnter(screen.getByTestId("new-task-header"));
  fireEvent.click(screen.getByTestId("new-task-header"));
  expect(screen.queryByLabelText("Title")).toBeNull();
  open();
  expect(screen.getByTestId("new-task-bar").className).not.toContain("border-sky-400");
});
