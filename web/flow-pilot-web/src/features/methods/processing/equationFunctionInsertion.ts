import type { components } from '../../../infrastructure/http/generated/schema';
import { EQUATION_FUNCTION_META } from './equationCatalogMeta';
import { maxMethodFormulaLength, type FormulaRange, type OperandCompletion } from './equationOperandCompletion';

type CatalogFunction = components['schemas']['EquationFunctionCapability'];
export type FunctionTemplate = { text: string; offsetFromEnd: number; arguments: number };

const functionPrefixPattern = /(?:^|[^A-Za-z0-9_.\]])([A-Za-z][A-Za-z0-9]*)$/;
const maxFunctionCompletions = 10;

function formatSeriesToken(name?: string | null): string {
  const trimmed = name?.trim();
  return trimmed ? `[${trimmed}]` : '[Spectrum]';
}

function buildTemplate(
  fnName: string,
  preferredSeries?: string | null,
  secondSeries?: string | null,
): FunctionTemplate | undefined {
  if (!Object.hasOwn(EQUATION_FUNCTION_META, fnName)) return undefined;
  const meta = EQUATION_FUNCTION_META[fnName];
  if (!meta) return undefined;
  const first = formatSeriesToken(preferredSeries);
  const second = secondSeries?.trim() ? `[${secondSeries.trim()}]` : first;
  const text = meta.template.replace('{series2}', second).replace('{series}', first);
  return { text, offsetFromEnd: meta.caretOffsetFromEnd, arguments: meta.arguments };
}

/**
 * Returns an insertion template for functions supported by offline numeric preview.
 * Resolves series placeholders from declared operands instead of hardcoding `[All]`.
 */
export function numericFunctionTemplate(
  fn: CatalogFunction,
  preferredSeries?: string | null,
  secondSeries?: string | null,
): FunctionTemplate | undefined {
  if (!fn.supportsOfflinePreview || fn.previewMaxArguments == null) return undefined;
  const template = buildTemplate(fn.name, preferredSeries, secondSeries);
  if (template && fn.spectrumUvMinArguments <= template.arguments && fn.previewMaxArguments >= template.arguments) {
    return template;
  }
  return undefined;
}

/**
 * Returns an editable template for any catalog function (including CSV/draft-only Spectroscopy
 * and Statistics functions). Callers should label non-numeric-preview entries appropriately.
 */
export function catalogFunctionTemplate(
  fn: CatalogFunction,
  preferredSeries?: string | null,
  secondSeries?: string | null,
): FunctionTemplate | undefined {
  const numeric = numericFunctionTemplate(fn, preferredSeries, secondSeries);
  if (numeric) return numeric;
  const template = buildTemplate(fn.name, preferredSeries, secondSeries);
  if (template && fn.spectrumUvMinArguments <= template.arguments && fn.spectrumUvMaxArguments >= template.arguments) {
    return template;
  }
  return undefined;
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
  preferredSeries?: string | null,
  secondSeries?: string | null,
): OperandCompletion[] {
  if (start !== end || start < 0 || end > expression.length || isInsideStringLiteral(expression, start)) return [];
  const match = functionPrefixPattern.exec(expression.slice(0, start));
  if (!match) return [];
  const token = match[1];
  const query = token.toLowerCase();
  const tokenStart = start - token.length;
  const hasParen = expression.slice(end).startsWith('(');

  return functions.flatMap((fn) => {
    const template = numericFunctionTemplate(fn, preferredSeries, secondSeries);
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
