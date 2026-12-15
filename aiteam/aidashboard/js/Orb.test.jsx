import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, render } from "@testing-library/react";
import Orb, { getPalette } from "./Orb.jsx";

const lum = ([r, g, b]) => 0.2126 * r + 0.7152 * g + 0.0722 * b;
const sat = ([r, g, b]) => (Math.max(r, g, b) - Math.min(r, g, b)) / (Math.max(r, g, b) || 1);

it("defaults to the dark palette", () => {
  expect(getPalette()).toBe(getPalette("dark"));
  expect(getPalette().theme).toBe("dark");
});

it("returns different palettes for light and dark", () => {
  const light = getPalette("light");
  const dark = getPalette("dark");
  expect(light).not.toBe(dark);
  expect(light.theme).toBe("light");
  expect(light.composite).not.toBe(dark.composite);
});

it("dark keeps the original colours and additive blending", () => {
  const dark = getPalette("dark");
  expect(dark.stateRgb).toEqual({ waiting: [240, 184, 72], error: [240, 96, 96], off: [130, 138, 150] });
  expect(dark.composite).toBe("lighter");
  expect(dark.accent([104, 226, 170])).toEqual([104, 226, 170]);
});

it("light colours are darker or more saturated than dark", () => {
  const light = getPalette("light");
  const dark = getPalette("dark");
  for (const key of Object.keys(dark.stateRgb)) {
    const l = light.stateRgb[key];
    const d = dark.stateRgb[key];
    expect(lum(l) < lum(d) || sat(l) > sat(d)).toBe(true);
  }
  for (const rgb of [[104, 226, 170], [120, 156, 255]]) {
    const l = light.accent(rgb);
    expect(lum(l) < lum(rgb) || sat(l) > sat(rgb)).toBe(true);
  }
  expect(light.composite).toBe("source-over");
});

// --- Integration: render <Orb> against a mocked canvas context (reduced motion => one still frame).
let contexts;
let gradientColors;
let originalGetContext;
let originalMatchMedia;

beforeEach(() => {
  contexts = [];
  gradientColors = [];
  originalGetContext = HTMLCanvasElement.prototype.getContext;
  originalMatchMedia = window.matchMedia;
  const made = new WeakMap();
  HTMLCanvasElement.prototype.getContext = function getContext() {
    if (!made.has(this)) {
      const ops = [];
      let composite = "source-over";
      const gradient = { addColorStop: (_o, color) => gradientColors.push(color) };
      const ctx = {
        ops,
        scale() {},
        clearRect() {},
        fillRect() {},
        beginPath() {},
        moveTo() {},
        lineTo() {},
        stroke() {},
        arc() {},
        fill() {},
        drawImage() {},
        createRadialGradient: () => gradient,
        get globalCompositeOperation() {
          return composite;
        },
        set globalCompositeOperation(v) {
          composite = v;
          ops.push(v);
        },
      };
      made.set(this, ctx);
      contexts.push(ctx);
    }
    return made.get(this);
  };
  window.matchMedia = () => ({ matches: true, addEventListener() {}, removeEventListener() {} });
});

afterEach(() => {
  cleanup();
  HTMLCanvasElement.prototype.getContext = originalGetContext;
  window.matchMedia = originalMatchMedia;
});

// contexts[0] is the visible canvas; later ones are the sprite / tint buffers.
const mainOps = () => contexts[0].ops;

it("Orb draws with additive blending and a white sprite for the dark theme", () => {
  render(<Orb state="idle" rgb={[104, 226, 170]} theme="dark" />);
  expect(mainOps()).toContain("lighter");
  expect(gradientColors.some((c) => c.includes("255,255,255"))).toBe(true);
  expect(gradientColors.some((c) => c.includes("120,130,150"))).toBe(false);
});

it("Orb draws with normal blending and the light sprite for the light theme", () => {
  render(<Orb state="idle" rgb={[104, 226, 170]} theme="light" />);
  expect(mainOps()).not.toContain("lighter");
  expect(mainOps()).toContain("source-over");
  expect(gradientColors.some((c) => c.includes("120,130,150"))).toBe(true);
});

it("Orb rebuilds the sprite and switches blending when the theme prop changes", () => {
  const { rerender } = render(<Orb state="idle" rgb={[104, 226, 170]} theme="dark" />);
  expect(mainOps()).toContain("lighter");
  expect(gradientColors.some((c) => c.includes("120,130,150"))).toBe(false);
  const before = mainOps().length;

  rerender(<Orb state="idle" rgb={[104, 226, 170]} theme="light" />);
  expect(gradientColors.some((c) => c.includes("120,130,150"))).toBe(true);
  expect(mainOps().slice(before)).not.toContain("lighter");
  expect(mainOps().length).toBeGreaterThan(before);
});
