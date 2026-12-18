import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

const auth = { username: "alice", canEdit: true, logout: vi.fn(), openLogin: vi.fn() };
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));

import SideMenu from "./SideMenu.jsx";

beforeEach(() => {
  window.localStorage.clear();
  Object.assign(auth, { username: "alice", canEdit: true });
});
afterEach(cleanup);

const setup = (props = {}) =>
  render(<SideMenu activePage={null} onSelect={() => {}} theme="system" onThemeChange={() => {}} {...props} />);

it("account button sits between the hamburger and Agents", () => {
  setup();
  const burger = screen.getByRole("button", { name: "Expand menu" });
  const account = screen.getByTestId("account-button");
  const agents = screen.getByRole("button", { name: "Agents" });
  expect(burger.compareDocumentPosition(account) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(account.compareDocumentPosition(agents) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

it.each([
  ["system", "light"],
  ["light", "dark"],
  ["dark", "system"],
])("theme %s cycles to %s", (theme, next) => {
  const onThemeChange = vi.fn();
  setup({ theme, onThemeChange });
  fireEvent.click(screen.getByTestId("theme-cycle-button"));
  expect(onThemeChange).toHaveBeenCalledWith(next);
});

it.each([
  ["system", "Theme: System"],
  ["light", "Theme: Light"],
  ["dark", "Theme: Dark"],
])("aria-label for %s", (theme, label) => {
  setup({ theme });
  expect(screen.getByTestId("theme-cycle-button").getAttribute("aria-label")).toBe(label);
});

it("theme button present when logged out and Config absent", () => {
  auth.canEdit = false;
  setup();
  expect(screen.getByTestId("theme-cycle-button")).toBeTruthy();
  expect(screen.queryByRole("button", { name: "Config" })).toBeNull();
});

it("Logs button is shown when logged in and absent when logged out", () => {
  setup();
  expect(screen.getByRole("button", { name: "Logs" })).toBeTruthy();
  cleanup();
  auth.canEdit = false;
  setup();
  expect(screen.queryByRole("button", { name: "Logs" })).toBeNull();
});

it("theme button is the last button in the nav", () => {
  setup();
  const buttons = screen.getAllByRole("button");
  expect(buttons[buttons.length - 1]).toBe(screen.getByTestId("theme-cycle-button"));
});
