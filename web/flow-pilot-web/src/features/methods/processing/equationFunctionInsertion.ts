import type { components } from '../../../infrastructure/http/generated/schema';
import { maxMethodFormulaLength, type FormulaRange } from './equationOperandCompletion';

type CatalogFunction = components['schemas']['EquationFunctionCapability'];
type FunctionTemplate = { text: string; offsetFromEnd: number; arguments: number };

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
