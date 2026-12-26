import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, render, screen, waitFor } from "@testing-library/react";

const apiFetch = vi.fn();
vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => apiFetch(...a) }));

import { AppVersion } from "./AppVersion.jsx";

beforeEach(() => {
  apiFetch.mockReset();
});
afterEach(cleanup);

it("shows v-prefixed version", async () => {
  apiFetch.mockResolvedValue({ ok: true, json: async () => ({ version: "abc1234" }) });
  render(<AppVersion />);
  expect((await screen.findByTestId("app-version")).textContent).toBe("vabc1234");
  expect(apiFetch).toHaveBeenCalledTimes(1);
});

it("shows dev without v", async () => {
  apiFetch.mockResolvedValue({ ok: true, json: async () => ({ version: "dev" }) });
  render(<AppVersion />);
  expect((await screen.findByTestId("app-version")).textContent).toBe("dev");
});

it("renders nothing when fetch rejects", async () => {
  let settled = false;
  apiFetch.mockImplementation(() => {
    const p = Promise.reject(new Error("boom"));
    p.catch(() => {}).then(() => { settled = true; });
    return p;
  });
  render(<AppVersion />);
  await waitFor(() => expect(settled).toBe(true));
  expect(screen.queryByTestId("app-version")).toBeNull();
});

it("renders nothing on non-OK response", async () => {
  apiFetch.mockResolvedValue({ ok: false, status: 500, json: async () => ({ version: "abc1234" }) });
  render(<AppVersion />);
  await waitFor(() => expect(apiFetch).toHaveBeenCalled());
  await Promise.resolve();
  expect(screen.queryByTestId("app-version")).toBeNull();
});
