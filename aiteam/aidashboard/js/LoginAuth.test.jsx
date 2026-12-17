// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { AuthProvider, UNAUTHORIZED_EVENT, apiFetch, useAuth } from "./auth.jsx";
import LoginPage from "./LoginPage.jsx";

const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn();
  vi.stubGlobal("fetch", fetchMock);
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

function Probe() {
  const a = useAuth();
  return (
    <div>
      <span data-testid="s">{`${a.status}|${a.username}|${a.canEdit}|${a.loginOpen}|${a.loginReason}`}</span>
      <button onClick={a.openLogin}>open</button>
      <button onClick={a.closeLogin}>close</button>
      <button onClick={a.logout}>logout</button>
      <button onClick={() => a.login("bob", "pw", true).catch((e) => (document.title = e.message))}>login</button>
    </div>
  );
}
const state = () => screen.getByTestId("s").textContent;

test("apiFetch dispatches unauthorized event on 401 outside auth routes", async () => {
  const handler = vi.fn();
  window.addEventListener(UNAUTHORIZED_EVENT, handler);
  fetchMock.mockResolvedValue(res(401, {}));
  await apiFetch("/api/tasks");
  expect(handler).toHaveBeenCalledTimes(1);
  await apiFetch("/api/auth/login");
  expect(handler).toHaveBeenCalledTimes(1);
  fetchMock.mockResolvedValue(res(200, {}));
  await apiFetch("/api/tasks", { method: "POST" });
  expect(fetchMock).toHaveBeenLastCalledWith("/api/tasks", { credentials: "same-origin", method: "POST" });
  expect(handler).toHaveBeenCalledTimes(1);
  window.removeEventListener(UNAUTHORIZED_EVENT, handler);
});

test("session check authenticated, then logout, open/close login", async () => {
  fetchMock.mockResolvedValueOnce(res(200, { username: "amy" }));
  render(<AuthProvider><Probe /></AuthProvider>);
  await waitFor(() => expect(state()).toBe("authenticated|amy|true|false|null"));
  fireEvent.click(screen.getByText("open"));
  expect(state()).toContain("|false|null"); // loginOpen is false while authenticated
  fetchMock.mockResolvedValueOnce(res(200, {}));
  fireEvent.click(screen.getByText("logout"));
  await waitFor(() => expect(state()).toContain("anonymous|null|false|true"));
  fireEvent.click(screen.getByText("close"));
  expect(state()).toContain("false|null");
});

test("anonymous on 401 and on network error", async () => {
  fetchMock.mockResolvedValueOnce(res(401, {}));
  const { unmount } = render(<AuthProvider><Probe /></AuthProvider>);
  await waitFor(() => expect(state()).toContain("anonymous"));
  unmount();
  fetchMock.mockRejectedValueOnce(new Error("net"));
  render(<AuthProvider><Probe /></AuthProvider>);
  await waitFor(() => expect(state()).toContain("anonymous"));
});

test("login success, failure messages and unauthorized event", async () => {
  fetchMock.mockResolvedValueOnce(res(401, {}));
  render(<AuthProvider><Probe /></AuthProvider>);
  await waitFor(() => expect(state()).toContain("anonymous"));
  fetchMock.mockResolvedValueOnce({ ok: false, status: 403, json: async () => ({ error: "Bad creds" }) });
  fireEvent.click(screen.getByText("login"));
  await waitFor(() => expect(document.title).toBe("Bad creds"));
  fetchMock.mockResolvedValueOnce({ ok: false, status: 500, json: async () => { throw new Error("x"); } });
  fireEvent.click(screen.getByText("login"));
  await waitFor(() => expect(document.title).toBe("Login failed (500)"));
  fetchMock.mockResolvedValueOnce(res(200, {}));
  fireEvent.click(screen.getByText("login"));
  await waitFor(() => expect(state()).toContain("authenticated|bob|true"));
  expect(JSON.parse(fetchMock.mock.calls.at(-1)[1].body)).toEqual({ username: "bob", password: "pw", rememberMe: true });
  act(() => {
    window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  });
  expect(state()).toBe("anonymous|null|false|true|expired");
});

test("LoginPage submits, shows errors and goes back", async () => {
  fetchMock.mockResolvedValueOnce(res(401, {}));
  render(
    <AuthProvider>
      <LoginPage theme="system" onThemeChange={() => {}} />
      <Probe />
    </AuthProvider>,
  );
  await waitFor(() => expect(state()).toContain("anonymous"));
  const submit = screen.getByRole("button", { name: "Sign in" });
  expect(submit.disabled).toBe(true);
  fireEvent.change(screen.getByLabelText("Username"), { target: { value: " bob " } });
  fireEvent.change(screen.getByLabelText("Password"), { target: { value: "pw" } });
  fireEvent.click(screen.getByTestId("login-remember"));
  fetchMock.mockResolvedValueOnce({ ok: false, status: 400, json: async () => ({ error: "Nope" }) });
  fireEvent.submit(screen.getByTestId("login-form"));
  expect((await screen.findByRole("alert")).textContent).toBe("Nope");
  expect(screen.getByLabelText("Password").value).toBe("");
  fireEvent.change(screen.getByLabelText("Password"), { target: { value: "pw2" } });
  fetchMock.mockResolvedValueOnce(res(200, { username: "bob" }));
  fireEvent.submit(screen.getByTestId("login-form"));
  await waitFor(() => expect(state()).toContain("authenticated|bob"));
  fireEvent.click(screen.getByText("Back to dashboard"));
});

test("LoginPage shows the expired notice", async () => {
  fetchMock.mockResolvedValueOnce(res(401, {}));
  render(
    <AuthProvider>
      <LoginPage theme="system" onThemeChange={() => {}} />
    </AuthProvider>,
  );
  await waitFor(() => expect(fetchMock).toHaveBeenCalled());
  act(() => {
    window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  });
  expect(screen.getByTestId("login-expired")).toBeTruthy();
});
