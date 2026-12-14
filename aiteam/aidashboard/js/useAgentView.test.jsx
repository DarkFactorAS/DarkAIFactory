import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import AgentSlots from "./AgentSlots.jsx";
import { AGENT_VIEW_STORAGE_KEY } from "./agentView.js";

const agents = [{ id: 1, name: "Steve", role: "Dev", llmProvider: "x", projects: [], capabilities: [] }];
let narrow;
let listeners;

function mockMatchMedia(initial) {
  narrow = initial;
  listeners = new Set();
  vi.stubGlobal("matchMedia", () => ({
    get matches() {
      return narrow;
    },
    addEventListener: (_, fn) => listeners.add(fn),
    removeEventListener: (_, fn) => listeners.delete(fn),
  }));
}
const resize = (value) => {
  narrow = value;
  listeners.forEach((fn) => fn({ matches: value }));
};
const pressed = () =>
  Array.from(screen.getByTestId("agent-view-selector").querySelectorAll("button"))
    .filter((b) => b.getAttribute("aria-pressed") === "true")
    .map((b) => b.textContent);

let setItem;
beforeEach(() => {
  window.localStorage.clear();
  setItem = vi.spyOn(Storage.prototype, "setItem");
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("{}", { status: 200 }))));
});
afterEach(() => {
  cleanup();
  setItem.mockRestore();
  vi.unstubAllGlobals();
});

const renderSlots = () => render(<AgentSlots agents={agents} nowMs={Date.now()} error={null} />);

it("narrow with no stored value shows None and writes nothing", async () => {
  mockMatchMedia(true);
  renderSlots();
  expect(pressed()).toEqual(["None"]);
  expect(screen.queryAllByTestId("agent-card")).toHaveLength(0);
  expect(setItem).not.toHaveBeenCalled();
  expect(window.localStorage.getItem(AGENT_VIEW_STORAGE_KEY)).toBeNull();
});

it("wide with no stored value shows Small", () => {
  mockMatchMedia(false);
  renderSlots();
  expect(pressed()).toEqual(["Small"]);
  expect(setItem).not.toHaveBeenCalled();
});

it("widening with no stored value goes back to Small", () => {
  mockMatchMedia(true);
  renderSlots();
  expect(pressed()).toEqual(["None"]);
  act(() => resize(false));
  expect(pressed()).toEqual(["Small"]);
  expect(setItem).not.toHaveBeenCalled();
});

it("a stored value wins on narrow screens", () => {
  window.localStorage.setItem(AGENT_VIEW_STORAGE_KEY, "medium");
  setItem.mockClear();
  mockMatchMedia(true);
  renderSlots();
  expect(pressed()).toEqual(["Medium"]);
});

it("picking Full while narrow persists and applies when wide", () => {
  mockMatchMedia(true);
  renderSlots();
  fireEvent.click(screen.getByRole("button", { name: "Full" }));
  expect(window.localStorage.getItem(AGENT_VIEW_STORAGE_KEY)).toBe("full");
  act(() => resize(false));
  expect(pressed()).toEqual(["Full"]);
  cleanup();
  renderSlots();
  expect(pressed()).toEqual(["Full"]);
});
