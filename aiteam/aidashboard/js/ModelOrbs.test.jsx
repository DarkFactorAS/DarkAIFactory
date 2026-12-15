import { afterEach, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";

const orbProps = [];
vi.mock("./Orb.jsx", () => ({
  default: (props) => {
    orbProps.push(props);
    return <div data-testid="orb" data-theme={props.theme} />;
  },
}));

import ModelOrbs from "./ModelOrbs.jsx";

afterEach(() => {
  cleanup();
  orbProps.length = 0;
});

for (const theme of ["light", "dark"]) {
  it(`passes theme="${theme}" down to every Orb`, () => {
    render(<ModelOrbs agents={[]} nowMs={Date.now()} theme={theme} />);
    expect(orbProps.length).toBeGreaterThan(0);
    expect(orbProps.every((p) => p.theme === theme)).toBe(true);
    for (const el of screen.getAllByTestId("orb")) expect(el.getAttribute("data-theme")).toBe(theme);
  });
}

it("styles the panel with light classes plus dark: variants", () => {
  render(<ModelOrbs agents={[]} nowMs={Date.now()} theme="light" />);
  const classes = screen.getByTestId("model-orbs").className.split(/\s+/);
  for (const c of ["bg-slate-50", "border-slate-200", "text-slate-800"]) expect(classes).toContain(c);
  expect(classes.some((c) => c.startsWith("dark:bg-"))).toBe(true);
  expect(classes).toContain("dark:border-slate-800");
  expect(classes).toContain("dark:text-slate-200");
});
