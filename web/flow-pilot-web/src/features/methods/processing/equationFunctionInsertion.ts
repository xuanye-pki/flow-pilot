import type { components } from '../../../infrastructure/http/generated/schema';
import { maxMethodFormulaLength, type FormulaRange, type OperandCompletion } from './equationOperandCompletion';

type CatalogFunction = components['schemas']['EquationFunctionCapability'];
type FunctionTemplate = { text: string; offsetFromEnd: number; arguments: number };

const functionPrefixPattern = /(?:^|[^A-Za-z0-9_.\]])([A-Za-z][A-Za-z0-9]*)$/;
const maxFunctionCompletions = 10;

// Exact editable Math & Trig templates from Spectrum UV 95cca4f's equationEngine.
// Other categories' templates can assume reference variables Flow Pilot has not declared.
const unary = new Set([
  'Exp', 'Ln', 'Sqr', 'Sqrt', 'Sin', 'Sinh', 'Asin', 'Asinh', 'Cos', 'Cosh', 'Acos', 'Acosh',
  'Tan', 'Tanh', 'Atan', 'Atanh',
]);

export function numericFunctionTemplate(fn: CatalogFunction): FunctionTemplate | undefined {
  if (!fn.supportsOfflinePreview || fn.category !== 'Math & Trig' || fn.previewMaxArguments == null) return;
  let template: FunctionTemplate | undefined;
  if (unary.has(fn.name)) template = { text: `${fn.name}()`, offsetFromEnd: 1, arguments: 1 };
  else if (fn.name === 'Pi') template = { text: 'Pi()', offsetFromEnd: 0, arguments: 0 };
  else if (fn.name === 'Log') template = { text: 'Log(, 10)', offsetFromEnd: 5, arguments: 2 };
  else if (fn.name === 'Atan2' || fn.name === 'Max' || fn.name === 'Min')
    template = { text: `${fn.name}(, )`, offsetFromEnd: 3, arguments: 2 };
  if (template && fn.spectrumUvMinArguments <= template.arguments && fn.previewMaxArguments >= template.arguments) return template;
}

export function insertFunctionTemplate(source: string, { start, end }: FormulaRange, template: FunctionTemplate) {
  if (!Number.isInteger(start) || !Number.isInteger(end) || start < 0 || start > end || end > source.length) return;
  if (source.length - (end - start) + template.text.length > maxMethodFormulaLength) return;
  return {
    text: source.slice(0, start) + template.text + source.slice(end),
    caret: start + template.text.length - template.offsetFromEnd,
  };
}

const operandTokenStop = /[\[\]\p{Cc}]/u;

function isInsideStringLiteral(expression: string, offset: number): boolean {
  let quote: "'" | '"' | undefined;
  for (let i = 0; i < offset; i++) {
    const ch = expression[i];
    if (quote) {
      // Matches NumericMethodEquation.ReadQuotedText: backslash escapes the following single character.
      if (ch === '\\') i++;
      else if (ch === quote) quote = undefined;
    } else if (ch === "'" || ch === '"') {
      quote = ch;
    } else if (ch === '[') {
      // Skip operand tokens using the same delimiter rules as equationOperandCompletion.ts.
      let j = i + 1;
      while (j < offset && !operandTokenStop.test(expression[j])) j++;
      if (j === offset) return false;
      i = expression[j] === ']' ? j : j - 1;
    }
  }
  return quote !== undefined;
}

export function functionCompletions(
  expression: string,
  { start, end }: FormulaRange,
  functions: readonly CatalogFunction[],
): OperandCompletion[] {
  if (start !== end || start < 0 || end > expression.length || isInsideStringLiteral(expression, start)) return [];
  const match = functionPrefixPattern.exec(expression.slice(0, start));
  if (!match) return [];
  const token = match[1];
  const query = token.toLowerCase();
  const tokenStart = start - token.length;
  const hasParen = expression.slice(end).startsWith('(');

  return functions.flatMap((fn) => {
    const template = numericFunctionTemplate(fn);
    if (!template || !fn.name.toLowerCase().startsWith(query)) return [];
    const label = fn.previewSignature ?? template.text;
    if (hasParen) {
      if (expression.length - token.length + fn.name.length > maxMethodFormulaLength) return [];
      return [{ start: tokenStart, end, label, text: fn.name, caret: tokenStart + fn.name.length + 1 }];
    }
    const inserted = insertFunctionTemplate(expression, { start: tokenStart, end }, template);
    if (!inserted) return [];
    return [{ start: tokenStart, end, label, text: template.text, caret: tokenStart + template.text.length - template.offsetFromEnd }];
  }).slice(0, maxFunctionCompletions);
}
