import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { NewTaskBar } from "./TaskEditor.jsx";

const speech = vi.hoisted(() => ({ stop: vi.fn(), start: vi.fn() }));

vi.mock("./auth.jsx", () => ({
  useAuth: () => ({ canEdit: true, openLogin: vi.fn() }),
  apiFetch: vi.fn(async () => ({
    ok: true,
    status: 200,
    json: async () => ({ projectKeys: ["DFAI"], projectKey: "DFAI" }),
  })),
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
    useWhisper: () => ({ ready: false, phase: "idle", seconds: 0, error: null, status: null, start: vi.fn(), stop: vi.fn() }),
    pickEngine: () => "web",
    loadSpeechPref: () => "auto",
    saveSpeechPref: () => {},
    webSpeechLang: () => "en-US",
    webSpeechSupported: true,
  };
});

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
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

it("does not open when the engine select is clicked", () => {
  render(<NewTaskBar />);
  fireEvent.click(screen.getByTestId("speech-engine-select"));
  expect(screen.queryByLabelText("Title")).toBeNull();
});

it("collapses via the chevron but not on a click in the Description", () => {
  render(<NewTaskBar />);
  open();
  fireEvent.click(screen.getByLabelText("Description"));
  expect(screen.getByLabelText("Title")).toBeTruthy();
  fireEvent.click(screen.getByTestId("description-expand-toggle"));
  expect(screen.queryByLabelText("Title")).toBeNull();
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
