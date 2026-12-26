// Shared provider colours (plain JS, no React). RGB values stay arrays because Orb takes `rgb` as [r, g, b].
export const PROVIDER_RGB = {
  Claude: [104, 226, 170],
  Copilot: [120, 156, 255],
};

export function providerRgb(provider, alpha = 1) {
  if (!Object.prototype.hasOwnProperty.call(PROVIDER_RGB, provider)) return null;
  const [r, g, b] = PROVIDER_RGB[provider];
  return `rgba(${r},${g},${b},${alpha})`;
}
