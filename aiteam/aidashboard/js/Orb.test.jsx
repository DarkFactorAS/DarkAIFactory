import { expect, it } from "vitest";
import { getPalette } from "./Orb.jsx";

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
