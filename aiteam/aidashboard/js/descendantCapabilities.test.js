import { test } from "vitest";
import assert from 'node:assert/strict';
import { descendantCapabilities } from './groupByParent.js';

const t = (key, parentKey) => ({ key, parentKey });

test('no working descendants gives empty', () => {
  assert.deepEqual(descendantCapabilities([t('P-1'), t('C-1', 'P-1')], new Map(), 'P-1'), []);
});
test('one working subtask', () => {
  const caps = new Map([['c-1', ['Builder']]]);
  assert.deepEqual(descendantCapabilities([t('P-1'), t('C-1', 'P-1')], caps, 'P-1'), ['Builder']);
});
test('two subtasks with different capabilities', () => {
  const caps = new Map([['c-1', ['Review']], ['c-2', ['Builder']]]);
  const items = [t('P-1'), t('C-1', 'P-1'), t('C-2', 'p-1')];
  assert.deepEqual(descendantCapabilities(items, caps, 'p-1'), ['Builder', 'Review']);
});
test('two subtasks with the same capability give one entry', () => {
  const caps = new Map([['c-1', ['Builder']], ['c-2', ['Builder']]]);
  const items = [t('P-1'), t('C-1', 'P-1'), t('C-2', 'P-1')];
  assert.deepEqual(descendantCapabilities(items, caps, 'P-1'), ['Builder']);
});
test('nested sub-subtask rolls up to the top parent and includes the task itself', () => {
  const caps = new Map([['g-1', ['Review']], ['c-1', ['Builder']]]);
  const items = [t('P-1'), t('S-1', 'P-1'), t('G-1', 'S-1'), t('C-1', 'P-1')];
  assert.deepEqual(descendantCapabilities(items, caps, 'P-1'), ['Builder', 'Review']);
  assert.deepEqual(descendantCapabilities(items, new Map([['p-1', ['Planning']]]), 'P-1'), ['Planning']);
});
test('cycles terminate', () => {
  const caps = new Map([['b-1', ['Builder']]]);
  assert.deepEqual(descendantCapabilities([t('A-1', 'B-1'), t('B-1', 'A-1')], caps, 'A-1'), ['Builder']);
});
