import { describe, expect, it } from 'vitest';
import { compareNumberDrafts, parseNumberDraft, shiftDecimal } from './numberDraft';

describe('parseNumberDraft', () => {
  it('distinguishes an empty draft, zero and incomplete edits', () => {
    expect(parseNumberDraft('')).toEqual({ status: 'empty' });
    expect(parseNumberDraft('', { required: true })).toEqual({ status: 'invalid', issue: 'required' });
    expect(parseNumberDraft('0')).toMatchObject({ status: 'valid', decimal: { sign: 0 } });
    for (const draft of ['-', '.', '1.', '1e-']) {
      expect(parseNumberDraft(draft, { allowScientificNotation: true })).toEqual({ status: 'invalid', issue: 'incomplete' });
    }
  });

  it.each(['NaN', 'Infinity', '123abc', '1,23', '1 000', ' 1', '1\n', '0x10'])('rejects %j', (draft) => {
    expect(parseNumberDraft(draft)).toEqual({ status: 'invalid', issue: 'invalid' });
  });

  it('enforces notation, sign, integer and bounds independently', () => {
    expect(parseNumberDraft('1e2')).toMatchObject({ issue: 'notation' });
    expect(parseNumberDraft('-0.005', { allowNegative: false })).toMatchObject({ issue: 'negative' });
    expect(parseNumberDraft('4.00000000000000001', { integer: true })).toMatchObject({ issue: 'integer' });
    expect(parseNumberDraft('40e-1', { integer: true, allowScientificNotation: true })).toMatchObject({ status: 'valid' });
    expect(parseNumberDraft('199.9999999999999999', { min: 200 })).toMatchObject({ issue: 'min' });
    expect(parseNumberDraft('200.0000000000000001', { max: 200 })).toMatchObject({ issue: 'max' });
    expect(parseNumberDraft('1e309', { allowScientificNotation: true })).toMatchObject({ issue: 'representation' });
    expect(parseNumberDraft('1e-999', { allowScientificNotation: true })).toMatchObject({ issue: 'representation' });
  });

  it('compares and scales decimal text without rounding significant digits', () => {
    expect(compareNumberDrafts('9007199254740992', '9007199254740993')).toBeLessThan(0);
    expect(compareNumberDrafts('-1.020', '-1.02')).toBe(0);
    expect(compareNumberDrafts('-0.5', '-.51')).toBeGreaterThan(0);
    expect(shiftDecimal('546.10000000000001', -3)).toBe('0.54610000000000001');
    expect(shiftDecimal('0.54610000000000001', 3)).toBe('546.10000000000001');
  });
});
