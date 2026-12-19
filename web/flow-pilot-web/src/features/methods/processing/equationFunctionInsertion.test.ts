import { describe, expect, it } from 'vitest';
import type { components } from '../../../infrastructure/http/generated/schema';
import { insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';

const live = (name: string, min: number, max: number, category = 'Math & Trig'): components['schemas']['EquationFunctionCapability'] =>
  ({ name, category, spectrumUvMinArguments: min, spectrumUvMaxArguments: max, previewMaxArguments: max, supportsOfflinePreview: true });

describe('pinned numeric Formula function templates', () => {
  it.each([
    [live('Sqrt', 1, 1), 'Sqrt()', 5],
    [live('Log', 1, 2), 'Log(, 10)', 4],
    [live('Atan2', 2, 2), 'Atan2(, )', 6],
    [live('Pi', 0, 0), 'Pi()', 4],
    [live('Max', 2, 16), 'Max(, )', 4],
    [live('Min', 2, 16), 'Min(, )', 4],
  ] as const)('preserves the pinned template and first insertion caret for %o', (capability, full, caret) => {
    const template = numericFunctionTemplate(capability);
    expect(template).toBeDefined();
    expect(insertFunctionTemplate('2+old+[A]', { start: 2, end: 5 }, template!)).toEqual({
      text: `2+${full}+[A]`, caret: 2 + caret,
    });
  });

  it('does not turn inventory, lookalikes or unavailable signatures into insert destinations', () => {
    expect(numericFunctionTemplate(live('Mean', 1, 1, 'Statistics'))).toBeUndefined();
    expect(numericFunctionTemplate(live('constructor', 0, 16))).toBeUndefined();
    expect(numericFunctionTemplate({ ...live('Sqrt', 1, 1), supportsOfflinePreview: false })).toBeUndefined();
    expect(numericFunctionTemplate({ ...live('Atan2', 2, 2), previewMaxArguments: 1 })).toBeUndefined();
  });

  it('rejects invalid ranges and applies only within the draft limit with literal UTF-16 offsets', () => {
    const pi = numericFunctionTemplate(live('Pi', 0, 0))!;
    expect(insertFunctionTemplate('😀+旧+1', { start: 3, end: 4 }, pi)).toEqual({ text: '😀+Pi()+1', caret: 7 });
    expect(insertFunctionTemplate('abc', { start: 2, end: 1 }, pi)).toBeUndefined();
    expect(insertFunctionTemplate('abc', { start: 3, end: 4 }, pi)).toBeUndefined();
    expect(insertFunctionTemplate('abc', { start: -1, end: 1 }, pi)).toBeUndefined();
    expect(insertFunctionTemplate('x'.repeat(512), { start: 0, end: 0 }, pi)).toBeUndefined();
    expect(insertFunctionTemplate('x'.repeat(512), { start: 0, end: 4 }, pi)?.text).toHaveLength(512);
  });
});
