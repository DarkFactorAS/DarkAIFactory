import { test } from "vitest";
import assert from 'node:assert/strict';
import { ancestorsOfWorking } from './groupByParent.js';

const t = (key, parentKey) => ({ key, parentKey });

test('no working tasks', () => {
  assert.equal(ancestorsOfWorking([t('A-1'), t('A-2', 'A-1')], new Set()).size, 0);
});
test('direct parent', () => {
  assert.deepEqual([...ancestorsOfWorking([t('A-1'), t('A-2', 'A-1')], new Set(['a-2']))], ['a-1']);
});
test('3-level marks all ancestors, not the working child', () => {
  const r = ancestorsOfWorking([t('G-1'), t('P-1', 'G-1'), t('C-1', 'P-1')], new Set(['C-1']));
  assert.deepEqual([...r].sort(), ['g-1', 'p-1']);
});
test('non-working sibling not marked', () => {
  const r = ancestorsOfWorking([t('P-1'), t('C-1', 'P-1'), t('C-2', 'P-1')], new Set(['c-1']));
  assert.deepEqual([...r], ['p-1']);
});
test('multiple working descendants; working parent kept only with working descendant', () => {
  const items = [t('G'), t('P', 'G'), t('C1', 'P'), t('C2', 'P'), t('X')];
  const r = ancestorsOfWorking(items, new Set(['c1', 'c2', 'p', 'x']));
  assert.deepEqual([...r].sort(), ['g', 'p']);
});
test('missing parents, cycles and null input are safe', () => {
  assert.equal(ancestorsOfWorking(null, null).size, 0);
  assert.deepEqual([...ancestorsOfWorking([t('A', 'MISSING')], new Set(['a']))], ['missing']);
  const r = ancestorsOfWorking([t('A', 'B'), t('B', 'A'), t('S', 'S')], new Set(['a', 's']));
  assert.deepEqual([...r], ['b']);
});
