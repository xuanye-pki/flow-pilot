import { describe, expect, it } from 'vitest';
import { colors } from '../../../shared/tokens/designTokens';
import { EQUATION_OPERATORS } from './equationCatalogMeta';
import {
  defaultEquationCondition,
  defaultEquationResult,
  evaluateEquationCondition,
  formatEquationDisplayNumber,
  resolveConditionAccent,
  resolveConditionSurface,
  resolveEquationTextColor,
} from './equationFormatting';

describe('equationFormatting', () => {
  it('resolves semantic text colors for light and dark themes without raw hex storage', () => {
    expect(resolveEquationTextColor('default', 'light')).toBe(colors.light.onSurface);
    expect(resolveEquationTextColor('default', 'dark')).toBe(colors.dark.onSurface);
    expect(resolveEquationTextColor('teal', 'light')).toBe(colors.series.teal);
    expect(resolveEquationTextColor('teal', 'dark')).toBe(colors.series.tealDark);
    expect(resolveEquationTextColor('blue', 'dark')).toBe(colors.series.blueDark);
    expect(resolveEquationTextColor('amber', 'light')).toBe(colors.series.amber);
    expect(resolveEquationTextColor('rose', 'dark')).toBe(colors.series.roseDark);
    expect(resolveEquationTextColor('violet', 'light')).toBe(colors.series.violet);
  });

  it('resolves condition fill surfaces and accents from semantic status tokens', () => {
    expect(resolveConditionSurface('positive', 'light')).toBe(colors.light.statusSurface.positive);
    expect(resolveConditionSurface('negative', 'dark')).toBe(colors.dark.statusSurface.negative);
    expect(resolveConditionAccent('caution', 'dark')).toBe(colors.dark.status.caution);
    expect(resolveConditionSurface('', 'light')).toBe('');
    expect(resolveConditionAccent('unknown', 'light')).toBe('');
  });

  it('formats numbers using DecimalPlace (0-15) and SignificantFigure (1-15)', () => {
    expect(formatEquationDisplayNumber(1.8642, { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 0 })).toBe('2');
    expect(formatEquationDisplayNumber(1.8642, { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 2 })).toBe('1.86');
    expect(formatEquationDisplayNumber(1.8642, { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 6 })).toBe('1.864200');
    expect(formatEquationDisplayNumber(123.456, { mode: 'SignificantFigure', significantFigure: 1, decimalPlace: 2 })).toBe('100');
    expect(formatEquationDisplayNumber(123.456, { mode: 'SignificantFigure', significantFigure: 4, decimalPlace: 2 })).toBe('123.5');
    expect(formatEquationDisplayNumber(-0, { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 2 })).toBe('-0');
    expect(formatEquationDisplayNumber(Number.NaN, { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 2 })).toBe('—');
  });

  it('evaluates all 8 condition operators and 4 action types against server-returned values', () => {
    const base = defaultEquationCondition();
    const cases = [
      { op: '=', v1: '1.86', v2: null, value: 1.86, expected: true },
      { op: '<>', v1: '2.00', v2: null, value: 1.86, expected: true },
      { op: '<', v1: '2.00', v2: null, value: 1.86, expected: true },
      { op: '<=', v1: '1.86', v2: null, value: 1.86, expected: true },
      { op: '>', v1: '1.90', v2: null, value: 1.86, expected: false },
      { op: '>=', v1: '1.86', v2: null, value: 1.86, expected: true },
      { op: 'Between', v1: '1.80', v2: '2.00', value: 1.86, expected: true },
      { op: 'NotBetween', v1: '1.80', v2: '2.00', value: 1.86, expected: false },
    ] as const;

    for (const c of cases) {
      const cond = {
        ...base,
        targetVariable: 'Purity',
        operator: c.op,
        value1: c.v1,
        value2: c.v2,
        trueAction: { actionType: 'AddText', extra: '(Pass)', applyToRow: true, fillColor: 'positive' },
        falseAction: { actionType: 'ReplaceWithText', extra: 'FAIL', applyToRow: false, fillColor: 'negative' },
      };
      const result = evaluateEquationCondition(cond, '1.86', c.value, 'Purity');
      expect(result.active).toBe(true);
      if (c.expected) {
        expect(result.text).toBe('1.86 (Pass)');
        expect(result.fillTone).toBe('positive');
        expect(result.applyToRow).toBe(true);
      } else {
        expect(result.text).toBe('FAIL');
        expect(result.fillTone).toBe('negative');
        expect(result.applyToRow).toBe(false);
      }
    }

    const styleOnly = evaluateEquationCondition({
      ...base,
      targetVariable: 'Purity',
      operator: '>',
      value1: '1.0',
      trueAction: { actionType: 'StyleChangeOnly', extra: null, applyToRow: false, fillColor: 'information' },
    }, '1.86', 1.86, 'Purity');
    expect(styleOnly).toEqual({ active: true, text: '1.86', fillTone: 'information', applyToRow: false });

    const none = evaluateEquationCondition({
      ...base,
      targetVariable: 'Purity',
      operator: '>',
      value1: '1.0',
      trueAction: { actionType: 'None', extra: null, applyToRow: false, fillColor: '' },
    }, '1.86', 1.86, 'Purity');
    expect(none.active).toBe(false);
  });

  it('builds safe defaults for column result and condition', () => {
    expect(defaultEquationResult('Purity_260_280')).toEqual({
      columnName: 'Purity_260_280',
      unit: null,
      color: 'default',
      decimalSetting: { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 4 },
    });
  });

  it('marks all 16 Equation operators as publish-supported without numeric-preview-only labels', () => {
    expect(EQUATION_OPERATORS).toHaveLength(16);
    for (const op of EQUATION_OPERATORS) {
      expect(op.publishSupported).toBe(true);
      expect(op.description).not.toMatch(/numeric preview only/i);
    }
  });
});
