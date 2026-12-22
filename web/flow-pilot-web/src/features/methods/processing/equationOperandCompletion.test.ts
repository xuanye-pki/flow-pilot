import { describe, expect, it } from 'vitest';
import { firstEquationOperandIssue, maxMethodFormulaLength, operandBracketEdit, operandCompletions } from './equationOperandCompletion';

const at = (start: number) => ({ start, end: start });
const names = ['Alpha', 'Beta', '校正 量'];

describe('Equation input-name completion ranges', () => {
  it('finds declared names by case-insensitive substring, including spaces and Unicode', () => {
    expect(operandCompletions('[]', at(1), names).map(({ label }) => label)).toEqual(['[Alpha]', '[Beta]', '[校正 量]']);
    expect(operandCompletions('[PH', at(3), names).map(({ label }) => label)).toEqual(['[Alpha]']);
    expect(operandCompletions('[ 量', at(3), names).map(({ label }) => label)).toEqual(['[校正 量]']);
  });

  it('replaces an existing token exactly, preserving adjacent operators and tokens', () => {
    expect(operandCompletions('2*[ALdraft]+[Beta]', at(5), names)).toEqual([
      { start: 2, end: 11, label: '[Alpha]', text: '[Alpha]', caret: 9 },
    ]);
    expect(operandCompletions('[AL + [Beta]', at(3), names)).toEqual([
      { start: 0, end: 3, label: '[Alpha]', text: '[Alpha]', caret: 7 },
    ]);
    expect(operandCompletions('[AL\n+ 1]', at(3), names)[0]?.end).toBe(3);
  });

  it('ignores outside/selected/control contexts, ambiguous and unsupported names, and overflowing inserts', () => {
    expect(operandCompletions('[Alpha] + 1', at(9), names)).toEqual([]);
    expect(operandCompletions('[Alpha]', { start: 2, end: 5 }, names)).toEqual([]);
    expect(operandCompletions('[AL\n', at(4), names)).toEqual([]);
    expect(operandCompletions('[', at(1), ['Alpha', 'alpha', ' Beta', 'A[B', 'C\0D', 'Safe']).map(({ label }) => label)).toEqual(['[Safe]']);
    expect(operandCompletions('x'.repeat(maxMethodFormulaLength - 1) + '[', at(maxMethodFormulaLength), names)).toEqual([]);
  });

  it('pairs brackets, moves over a close and removes an empty pair without editing unrelated text', () => {
    expect(operandBracketEdit('[', '2+3', at(2))).toEqual({ start: 2, end: 2, text: '[]', caret: 3 });
    expect(operandBracketEdit('[', '2+name', { start: 2, end: 6 })).toEqual({ start: 2, end: 6, text: '[name]', caret: 8 });
    expect(operandBracketEdit(']', '[]', at(1))).toEqual({ start: 1, end: 1, text: '', caret: 2 });
    expect(operandBracketEdit('Backspace', 'x[]', at(2))).toEqual({ start: 1, end: 3, text: '', caret: 1 });
    expect(operandBracketEdit('Backspace', '[A]', at(2))).toBeUndefined();
    expect(operandBracketEdit('[', 'x'.repeat(maxMethodFormulaLength), at(maxMethodFormulaLength))).toBeUndefined();
  });
});

describe('Equation declaration input validation matches Server whitespace boundaries', () => {
  const operand = { name: 'Alpha', shape: 'Scalar', scope: 'Sample', unit: 'A' };

  it.each(['name', 'unit'] as const)('does not treat literal U+FEFF as whitespace in the %s', (field) => {
    expect(firstEquationOperandIssue([{ ...operand, [field]: '\uFEFF' + operand[field] + '\uFEFF' }])).toBeUndefined();
  });

  it.each(['name', 'unit'] as const)('still rejects surrounding Unicode whitespace and embedded controls in the %s', (field) => {
    expect(firstEquationOperandIssue([{ ...operand, [field]: '\u2003' + operand[field] }])).toMatchObject({ index: 0, field });
    expect(firstEquationOperandIssue([{ ...operand, [field]: 'x\u0085' + operand[field] }])).toMatchObject({ index: 0, field });
  });
});
