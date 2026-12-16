import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

const auth = { username: "alice", canEdit: true, logout: vi.fn(), openLogin: vi.fn() };
const apiFetch = vi.fn();
vi.mock("./auth.jsx", () => ({ useAuth: () => auth, apiFetch: (...a) => apiFetch(...a) }));

import AccountMenu from "./AccountMenu.jsx";
import { ShutdownProvider } from "./systemShutdown.jsx";

beforeEach(() => {
  Object.assign(auth, { username: "alice", canEdit: true });
  auth.logout.mockClear();
  auth.openLogin.mockClear();
  apiFetch.mockReset();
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

it("expanded logged in shows the username label", () => {
  render(<AccountMenu expanded />);
  expect(screen.getByTestId("account-button").textContent).toContain("alice");
});

it("expanded logged out shows Log in label", () => {
  auth.canEdit = false;
  render(<AccountMenu expanded />);
  expect(screen.getByTestId("account-button").textContent).toContain("Log in");
});

it("collapsed renders no label span", () => {
  render(<AccountMenu expanded={false} />);
  expect(screen.getByTestId("account-button").querySelector("span")).toBeNull();
});

it("popover is fixed and positioned from the button rect", () => {
  render(<AccountMenu />);
  const btn = screen.getByTestId("account-button");
  btn.getBoundingClientRect = () => ({ right: 56, top: 60, left: 0, bottom: 90, width: 56, height: 30 });
  fireEvent.click(btn);
  const menu = screen.getByTestId("account-menu");
  expect(menu.className).toContain("fixed");
  expect(menu.style.left).toBe("64px");
  expect(menu.style.top).toBe("60px");
});

const json = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });

function mockApi(initial, post) {
  apiFetch.mockImplementation(async (url, options = {}) =>
    options.method === "POST" ? post() : json(200, initial()));
}

async function openMenu() {
  render(
    <ShutdownProvider>
      <AccountMenu />
    </ShutdownProvider>,
  );
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  fireEvent.click(screen.getByTestId("account-button"));
}

const posts = () => apiFetch.mock.calls.filter(([, o]) => o?.method === "POST");

it("shows the shutdown button when logged in", async () => {
  mockApi(() => ({ shutdown: null, agentsStopped: false }), () => json(201, {}));
  await openMenu();
  expect(screen.getByTestId("shutdown-button").disabled).toBe(false);
});

it("Cancel does not POST", async () => {
  mockApi(() => ({ shutdown: null, agentsStopped: false }), () => json(201, {}));
  await openMenu();
  fireEvent.click(screen.getByTestId("shutdown-button"));
  expect(screen.queryByTestId("account-menu")).toBeNull();
  expect(screen.getByTestId("shutdown-confirm")).toBeTruthy();
  fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
  expect(screen.queryByTestId("shutdown-confirm")).toBeNull();
  expect(posts()).toHaveLength(0);
});

it("Yes POSTs to /api/system/shutdown and closes the dialog", async () => {
  mockApi(() => ({ shutdown: null, agentsStopped: false }), () => json(201, { id: 1 }));
  await openMenu();
  fireEvent.click(screen.getByTestId("shutdown-button"));
  fireEvent.click(screen.getByRole("button", { name: "Yes, shut down" }));
  await waitFor(() => expect(screen.queryByTestId("shutdown-confirm")).toBeNull());
  expect(posts()).toHaveLength(1);
  expect(posts()[0][0]).toBe("/api/system/shutdown");
});

it("shows a 409 error inside the dialog", async () => {
  mockApi(() => ({ shutdown: null, agentsStopped: false }), () => json(409, { error: "A shutdown is already in progress." }));
  await openMenu();
  fireEvent.click(screen.getByTestId("shutdown-button"));
  fireEvent.click(screen.getByRole("button", { name: "Yes, shut down" }));
  expect((await screen.findByRole("alert")).textContent).toBe("A shutdown is already in progress.");
  expect(screen.getByTestId("shutdown-confirm")).toBeTruthy();
});

it("disables the button while a shutdown is requested", async () => {
  mockApi(() => ({ shutdown: { id: 1, state: "requested" }, agentsStopped: false }), () => json(201, {}));
  render(
    <ShutdownProvider>
      <AccountMenu />
    </ShutdownProvider>,
  );
  fireEvent.click(screen.getByTestId("account-button"));
  await waitFor(() => expect(screen.getByTestId("shutdown-button").disabled).toBe(true));
  expect(screen.getByTestId("shutdown-button").title).toBe("Shutdown in progress");
});
