import { expect, test } from 'vitest';
import { PROVIDER_RGB, providerRgb } from './providerColors.js';

test('PROVIDER_RGB holds the provider arrays', () => {
  expect(PROVIDER_RGB.Claude).toEqual([104, 226, 170]);
  expect(PROVIDER_RGB.Copilot).toEqual([120, 156, 255]);
});

test('providerRgb returns rgba strings for known providers', () => {
  expect(providerRgb('Claude')).toBe('rgba(104,226,170,1)');
  expect(providerRgb('Copilot', 0.2)).toBe('rgba(120,156,255,0.2)');
});

test('providerRgb returns null for unknown providers', () => {
  expect(providerRgb('X')).toBeNull();
});
