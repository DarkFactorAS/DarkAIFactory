import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import ViewSettingsBar from "./ViewSettingsBar.jsx";
import useViewSettings from "./useViewSettings.js";
import { VIEW_SECTIONS, VIEW_SETTINGS_STORAGE_KEY, defaultViewSettings } from "./viewSettings.js";

function Wrapper() {
  const { visibility, toggle, showAll } = useViewSettings();
  return <ViewSettingsBar visibility={visibility} onToggle={toggle} onShowAll={showAll} />;
}

const stored = () => JSON.parse(window.localStorage.getItem(VIEW_SETTINGS_STORAGE_KEY));

beforeEach(() => window.localStorage.clear());
afterEach(cleanup);

it("renders all sections visible with Show all disabled", () => {
  render(<ViewSettingsBar visibility={defaultViewSettings()} onToggle={() => {}} onShowAll={() => {}} />);
  const bar = screen.getByTestId("view-settings-bar");
  expect(bar.getAttribute("role")).toBe("toolbar");
  const buttons = VIEW_SECTIONS.map(({ id }) => screen.getByTestId(`view-toggle-${id}`));
  expect(buttons).toHaveLength(9);
  VIEW_SECTIONS.forEach(({ id, label }, i) => {
    expect(buttons[i].getAttribute("aria-pressed")).toBe("true");
    expect(buttons[i].getAttribute("aria-label")).toBe(`Hide ${label}`);
    expect(buttons[i].getAttribute("title")).toBeNull();
    const tip = screen.getByTestId(`view-tooltip-${id}`);
    expect(tip.getAttribute("role")).toBe("tooltip");
    expect(tip.textContent).toBe(`Hide ${label}`);
  });
  expect(screen.getByTestId("view-show-all").disabled).toBe(true);
});

it("calls onToggle with the section id", () => {
  const onToggle = vi.fn();
  render(<ViewSettingsBar visibility={defaultViewSettings()} onToggle={onToggle} onShowAll={() => {}} />);
  fireEvent.click(screen.getByTestId("view-toggle-backlog"));
  expect(onToggle).toHaveBeenCalledWith("backlog");
});

it("toggling with the real hook updates label, pressed state and storage", () => {
  render(<Wrapper />);
  const btn = screen.getByTestId("view-toggle-backlog");
  fireEvent.click(btn);
  expect(btn.getAttribute("aria-pressed")).toBe("false");
  expect(btn.getAttribute("aria-label")).toBe("Show Backlog");
  expect(screen.getByTestId("view-tooltip-backlog").textContent).toBe("Show Backlog");
  expect(stored().backlog).toBe(false);
});

it("Show all restores every section and storage", () => {
  render(<Wrapper />);
  fireEvent.click(screen.getByTestId("view-toggle-backlog"));
  fireEvent.click(screen.getByTestId("view-toggle-usage"));
  fireEvent.click(screen.getByTestId("view-show-all"));
  VIEW_SECTIONS.forEach(({ id }) => {
    expect(screen.getByTestId(`view-toggle-${id}`).getAttribute("aria-pressed")).toBe("true");
  });
  expect(stored()).toEqual(defaultViewSettings());
});
