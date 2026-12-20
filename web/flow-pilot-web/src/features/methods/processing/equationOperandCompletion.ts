export const formulaTextareaValue = (text: string) => text.replace(/\r\n?/gu, '\n');

export const maxMethodFormulaLength = 512;

export type FormulaRange = { start: number; end: number };
export type FormulaReplacement = FormulaRange & { text: string; caret: number };
export type OperandCompletion = FormulaReplacement & { label: string };

const invalidNameCharacter = /[\[\]\p{Cc}]/u;

export function operandCompletions(expression: string, { start, end }: FormulaRange, names: readonly string[]): OperandCompletion[] {
  if (start !== end || start < 0 || end > expression.length) return [];
  const before = expression.slice(0, start);
  const opener = before.lastIndexOf('[');
  if (opener < 0) return [];
  const prefix = before.slice(opener + 1);
  if (invalidNameCharacter.test(prefix)) return [];

  // A closing bracket only belongs to this token if no other bracket or line
  // boundary intervenes. Don't swallow a neighbor when the current token is broken.
  const existingClose = expression.slice(end).match(/^[^\[\]\p{Cc}]*\]/u)?.[0].length ?? 0;
  const tokenEnd = end + existingClose;
  const query = prefix.toLowerCase();
  const valid = names.filter((name) => name.length > 0 && name.length <= 48 &&
    name === name.trim() && !invalidNameCharacter.test(name));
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
