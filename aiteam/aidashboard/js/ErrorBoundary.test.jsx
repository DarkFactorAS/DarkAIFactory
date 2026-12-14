import { afterEach, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import ErrorBoundary from "./ErrorBoundary.jsx";

afterEach(cleanup);

function Boom() {
  throw new Error("kaboom");
}

it("renders the fallback message and Reload button when a child throws", () => {
  const spy = vi.spyOn(console, "error").mockImplementation(() => {});
  render(
    <ErrorBoundary>
      <Boom />
    </ErrorBoundary>,
  );
  expect(screen.getByRole("alert").textContent).toContain("Something went wrong: kaboom");
  expect(screen.getByRole("button", { name: "Reload" })).toBeTruthy();
  spy.mockRestore();
});
