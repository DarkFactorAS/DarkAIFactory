import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

const auth = { username: "alice", canEdit: true, logout: vi.fn(), openLogin: vi.fn() };
vi.mock("./auth.jsx", () => ({ useAuth: () => auth }));

import AccountMenu from "./AccountMenu.jsx";

beforeEach(() => {
  Object.assign(auth, { username: "alice", canEdit: true });
  auth.logout.mockClear();
  auth.openLogin.mockClear();
});
afterEach(cleanup);

it("logged out: button logs in and no menu appears", () => {
  auth.canEdit = false;
  render(<AccountMenu />);
  fireEvent.click(screen.getByRole("button", { name: "Log in" }));
  expect(auth.openLogin).toHaveBeenCalled();
  expect(screen.queryByTestId("account-menu")).toBeNull();
});

it("shows the username when logged in", () => {
  render(<AccountMenu />);
  fireEvent.click(screen.getByTestId("account-button"));
  expect(screen.getByTestId("account-menu")).toBeTruthy();
  expect(screen.getByTestId("signed-in-user").textContent).toBe("Signed in as alice");
});

it("shows plain Signed in without username", () => {
  auth.username = "";
  render(<AccountMenu />);
  fireEvent.click(screen.getByTestId("account-button"));
  expect(screen.getByTestId("signed-in-user").textContent).toBe("Signed in");
});

it("Log out calls logout and closes the menu", () => {
  render(<AccountMenu />);
  fireEvent.click(screen.getByTestId("account-button"));
  fireEvent.click(screen.getByRole("button", { name: "Log out" }));
  expect(auth.logout).toHaveBeenCalled();
  expect(screen.queryByTestId("account-menu")).toBeNull();
});

it("Escape closes the menu", () => {
  render(<AccountMenu />);
  fireEvent.click(screen.getByTestId("account-button"));
  fireEvent.keyDown(document, { key: "Escape" });
  expect(screen.queryByTestId("account-menu")).toBeNull();
  expect(document.activeElement).toBe(screen.getByTestId("account-button"));
});

it("outside click closes the menu", () => {
  render(<AccountMenu />);
  fireEvent.click(screen.getByTestId("account-button"));
  fireEvent.mouseDown(document.body);
  expect(screen.queryByTestId("account-menu")).toBeNull();
});
