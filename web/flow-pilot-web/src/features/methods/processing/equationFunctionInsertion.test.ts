import { describe, expect, it } from 'vitest';
import type { components } from '../../../infrastructure/http/generated/schema';
import { functionCompletions, insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';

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

  it('expands templates for supported numeric functions and uses declared series operands instead of [All]', () => {
    expect(numericFunctionTemplate(live('Mean', 1, 1, 'Statistics'))).toEqual({
      text: 'Mean([Spectrum])', offsetFromEnd: 1, arguments: 1,
    });
    expect(numericFunctionTemplate(live('Mean', 1, 1, 'Statistics'), 'SampleA')).toEqual({
      text: 'Mean([SampleA])', offsetFromEnd: 1, arguments: 1,
    });
    expect(numericFunctionTemplate(live('Correl', 2, 2, 'Statistics'), 'SeriesX', 'SeriesY')).toEqual({
      text: 'Correl([SeriesX], [SeriesY])', offsetFromEnd: 1, arguments: 2,
    });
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

describe('Formula function prefix completions', () => {
  const catalog = [
    live('Sin', 1, 1),
    live('Sinh', 1, 1),
    { ...live('Sqrt', 1, 1), previewSignature: 'Sqrt(x)' },
    live('Sqr', 1, 1),
    live('Mean', 1, 1, 'Statistics'),
    { ...live('SampleFn', 1, 1), supportsOfflinePreview: false },
  ];

  it('matches editable catalog templates by case-insensitive prefix and caps results at 10', () => {
    expect(functionCompletions('2+sq', { start: 4, end: 4 }, catalog)).toEqual([
      { start: 2, end: 4, label: 'Sqrt(x)', text: 'Sqrt()', caret: 7 },
      { start: 2, end: 4, label: 'Sqr()', text: 'Sqr()', caret: 6 },
    ]);
    const many = Array.from({ length: 12 }, () => live('Sin', 1, 1));
    expect(functionCompletions('s', { start: 1, end: 1 }, many)).toHaveLength(10);
  });

  it('replaces only the function name when followed by an existing opening parenthesis', () => {
    expect(functionCompletions('sq([A])', { start: 2, end: 2 }, catalog)).toEqual([
      { start: 0, end: 2, label: 'Sqrt(x)', text: 'Sqrt', caret: 5 },
      { start: 0, end: 2, label: 'Sqr()', text: 'Sqr', caret: 4 },
    ]);
    expect(functionCompletions('x'.repeat(510) + 'sq(', { start: 512, end: 512 }, catalog)).toEqual([]);
  });

  it('ignores non-prefix boundaries, active selections, and overflowing template inserts', () => {
    expect(functionCompletions('[A]sq', { start: 5, end: 5 }, catalog)).toEqual([]);
    expect(functionCompletions('foo_sq', { start: 6, end: 6 }, catalog)).toEqual([]);
    expect(functionCompletions('sq', { start: 0, end: 2 }, catalog)).toEqual([]);
    expect(functionCompletions('x'.repeat(509) + 'sq', { start: 511, end: 511 }, catalog)).toEqual([]);
  });

  it('ignores single- and double-quoted string literals including escaped quotes and resumes after closing quote', () => {
    expect(functionCompletions('MetaD([S], "s', { start: 13, end: 13 }, catalog)).toEqual([]);
    expect(functionCompletions("MetaD([S], 's", { start: 13, end: 13 }, catalog)).toEqual([]);
    expect(functionCompletions('MetaD([S], "a\\"sq', { start: 16, end: 16 }, catalog)).toEqual([]);
    expect(functionCompletions("MetaD([S], 'a\\'sq", { start: 16, end: 16 }, catalog)).toEqual([]);
    expect(functionCompletions('MetaD([S], "a\\\\" + sq', { start: 21, end: 21 }, catalog)).toHaveLength(2);
    expect(functionCompletions("MetaD([S], 'a\\\\' + sq", { start: 21, end: 21 }, catalog)).toHaveLength(2);
    expect(functionCompletions('MetaD([S], "a\'b") + sq', { start: 22, end: 22 }, catalog)).toHaveLength(2);
    expect(functionCompletions("MetaD([S], 'a\"b') + sq", { start: 22, end: 22 }, catalog)).toHaveLength(2);
    expect(functionCompletions('MetaD([S], "done") + sq', { start: 23, end: 23 }, catalog)).toHaveLength(2);
  });

  it('skips operand tokens containing apostrophes or quotes outside string literals', () => {
    expect(functionCompletions("[Sample's A] + sq", { start: 17, end: 17 }, catalog)).toHaveLength(2);
    expect(functionCompletions("[Sample's A] + \"s", { start: 17, end: 17 }, catalog)).toEqual([]);
    expect(functionCompletions("[Sample's A] + \"done\" + sq", { start: 26, end: 26 }, catalog)).toHaveLength(2);
    expect(functionCompletions('[A\n"s', { start: 5, end: 5 }, catalog)).toEqual([]);
    expect(functionCompletions('"[A\'s]" + sq', { start: 12, end: 12 }, catalog)).toHaveLength(2);
    expect(functionCompletions('"[A\'s] + sq', { start: 11, end: 11 }, catalog)).toEqual([]);
  });
});
