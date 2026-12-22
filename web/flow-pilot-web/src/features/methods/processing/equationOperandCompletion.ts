import type { components } from '../../../infrastructure/http/generated/schema';

export const formulaTextareaValue = (text: string) => text.replace(/\r\n?/gu, '\n');

export const formulaTextareaOffset = (text: string, wireOffset: number) =>
  formulaTextareaValue(text.slice(0, wireOffset)).length;

// DOM offsets count each CRLF as one newline. Keep untouched wire text when inserting from a local control.
export function formulaWireOffset(text: string, domOffset: number): number {
  let wire = 0;
  for (let dom = 0; dom < domOffset && wire < text.length; dom += 1, wire += 1) {
    if (text[wire] === '\r' && text[wire + 1] === '\n') wire += 1;
  }
  return wire;
}

export const maxMethodFormulaLength = 512;
export const maxMethodEquationOperands = 12;

export type EquationOperand = components['schemas']['MethodEquationOperand'];
export type EquationOperandIssue = { index: number; field: 'name' | 'unit'; message: string };
export const emptyEquationOperands: EquationOperand[] = [];

export const newEquationOperand = (): EquationOperand => ({ name: '', shape: 'Scalar', scope: 'Sample' });

export function sameEquationOperands(left: EquationOperand[], right = emptyEquationOperands): boolean {
  return left === right || left.length === right.length && left.every((item, index) => {
    const other = right[index];
    return item.name === other.name && item.shape === other.shape && item.scope === other.scope &&
      (item.unit ?? null) === (other.unit ?? null) && Boolean(item.isResult) === Boolean(other.isResult);
  });
}

export type FormulaRange = { start: number; end: number };
export type FormulaReplacement = FormulaRange & { text: string; caret: number };
export type OperandCompletion = FormulaReplacement & { label: string };

const invalidNameCharacter = /[\[\]\p{Cc}]/u;
// .NET String.Trim uses Unicode White_Space; JavaScript trim also strips U+FEFF.
const surroundingWhitespace = /^\p{White_Space}|\p{White_Space}$/u;
const validOperandName = (name: string) => name.length > 0 && name.length <= 48 &&
  !surroundingWhitespace.test(name) && !invalidNameCharacter.test(name);

export function firstEquationOperandIssue(operands: EquationOperand[]): EquationOperandIssue | undefined {
  const names = new Set<string>();
  for (const [index, { name, unit }] of operands.entries()) {
    if (!validOperandName(name))
      return { index, field: 'name', message: 'Use 1–48 characters without brackets, control characters or surrounding spaces.' };
    // Handle exact duplicates and ASCII case locally. Server owns full ordinal Unicode comparison.
    const key = name.replace(/[A-Z]/g, (letter) => letter.toLowerCase());
    if (names.has(key)) return { index, field: 'name', message: 'Use a unique input name.' };
    names.add(key);
    if (unit != null && (!unit.length || unit.length > 24 || surroundingWhitespace.test(unit) || /\p{Cc}/u.test(unit)))
      return { index, field: 'unit', message: 'Use at most 24 characters without control characters or surrounding spaces.' };
  }
}

export function isInsideOperandToken(expression: string, { start, end }: FormulaRange): boolean {
  if (start !== end || start < 0 || end > expression.length) return false;
  const before = expression.slice(0, start);
  const opener = before.lastIndexOf('[');
  return opener >= 0 && !invalidNameCharacter.test(before.slice(opener + 1));
}

export function operandCompletions(expression: string, { start, end }: FormulaRange, names: readonly string[]): OperandCompletion[] {
  if (!isInsideOperandToken(expression, { start, end })) return [];
  const before = expression.slice(0, start);
  const opener = before.lastIndexOf('[');
  const prefix = before.slice(opener + 1);

  // A closing bracket only belongs to this token if no other bracket or line
  // boundary intervenes. Don't swallow a neighbor when the current token is broken.
  const existingClose = expression.slice(end).match(/^[^\[\]\p{Cc}]*\]/u)?.[0].length ?? 0;
  const tokenEnd = end + existingClose;
  const query = prefix.toLowerCase();
  const valid = names.filter(validOperandName);
  const counts = new Map<string, number>();
  for (const name of valid) {
    const key = name.toLowerCase();
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }

  return valid.flatMap((name) => {
    const key = name.toLowerCase();
    const text = `[${name}]`;
    if (counts.get(key) !== 1 || !key.includes(query) ||
        expression.length - (tokenEnd - opener) + text.length > maxMethodFormulaLength) return [];
    return [{ start: opener, end: tokenEnd, label: text, text, caret: opener + text.length }];
  });
}

export function operandBracketEdit(key: string, expression: string, { start, end }: FormulaRange): FormulaReplacement | undefined {
  if (key === '[') {
    const selected = expression.slice(start, end);
    const text = `[${selected}]`;
    if (expression.length - (end - start) + text.length > maxMethodFormulaLength) return;
    return { start, end, text, caret: start + (selected ? text.length : 1) };
  }
  if (start !== end) return;
  if (key === ']' && expression[start] === ']') return { start, end, text: '', caret: start + 1 };
  if (key === 'Backspace' && start > 0 && expression.slice(start - 1, start + 1) === '[]') {
    return { start: start - 1, end: start + 1, text: '', caret: start - 1 };
  }
}
