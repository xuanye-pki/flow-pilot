import type { components } from '../../../infrastructure/http/generated/schema';
import { i18n } from '../../../shared/i18n';

type Schemas = components['schemas'];
export type Formula = Schemas['WorkflowFormula'];
export type Equation = Schemas['WorkflowEquation'];
export type FormulaSpectrum = { source: string; unit?: string; start?: number; end?: number; interval?: number };

export const formulaFunctions = [
  { name: 'YVal', signature: i18n.t('workflows:formula.functions.yval.signature'), description: i18n.t('workflows:formula.functions.yval.description') },
  { name: 'abs', signature: i18n.t('workflows:formula.functions.abs.signature'), description: i18n.t('workflows:formula.functions.abs.description') },
  { name: 'sqrt', signature: i18n.t('workflows:formula.functions.sqrt.signature'), description: i18n.t('workflows:formula.functions.sqrt.description') },
  { name: 'ln', signature: i18n.t('workflows:formula.functions.ln.signature'), description: i18n.t('workflows:formula.functions.ln.description') },
  { name: 'log', signature: i18n.t('workflows:formula.functions.log.signature'), description: i18n.t('workflows:formula.functions.log.description') },
  { name: 'exp', signature: i18n.t('workflows:formula.functions.exp.signature'), description: i18n.t('workflows:formula.functions.exp.description') },
  { name: 'min', signature: i18n.t('workflows:formula.functions.min.signature'), description: i18n.t('workflows:formula.functions.min.description') },
  { name: 'max', signature: i18n.t('workflows:formula.functions.max.signature'), description: i18n.t('workflows:formula.functions.max.description') },
];

export const plannedFunctions = [
  'YMax', 'YMin', 'XYMax', 'XYMin', 'Area', 'Height', 'PeakX', 'XVal', 'Npts',
  'Interval', 'Start', 'End', 'If', 'Smooth', 'Derivative',
];

export const formulaName = /^[\p{L}_][\p{L}\p{Nd}_]*$/u;
const decimal = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?$/i;

function scaled(value: number, precision: number) {
  const [mantissa, exponent = '0'] = String(value).split('e');
  const [whole, fraction = ''] = mantissa.split('.');
  return BigInt(whole + fraction) * 10n ** BigInt(precision + Number(exponent) - fraction.length);
}

function decimalPlaces(value: number) {
  const [mantissa, exponent = '0'] = String(value).split('e');
  return (mantissa.split('.')[1]?.length ?? 0) - Number(exponent);
}

export function sampleCoordinate(raw: string, spectrum?: FormulaSpectrum) {
  const { start, end, interval } = spectrum ?? {};
  if (start == null || end == null || interval == null || interval <= 0 ||
      ![start, end, interval].every(Number.isFinite)) return undefined;
  const text = raw.trim();
  const x = Number(text);
  if (!decimal.test(text) || !Number.isFinite(x) || x < Math.min(start, end) || x > Math.max(start, end)) return undefined;
  const precision = Math.max(0, decimalPlaces(start), decimalPlaces(interval));
  const index = Math.round((x - start) / interval);
  if (!Number.isSafeInteger(index)) return undefined;
  // Match the server's decimal grid before conversion to binary64.
  const point = scaled(start, precision) + BigInt(index) * scaled(interval, precision);
  return x === Number(`${point}e-${precision}`) ? x : undefined;
}

export function singleYVal(expression: string) {
  let text = expression.trim();
  while (text.startsWith('(') && text.endsWith(')')) text = text.slice(1, -1).trim();
  const opening = /^YVal\s*\(/.exec(text);
  if (!opening) return false;
  let depth = 1;
  for (let i = opening[0].length; i < text.length; i++) {
    if (text[i] === '(') depth++;
    if (text[i] === ')' && --depth === 0) return i === text.length - 1;
  }
  return false;
}

export function readPositions(steps: Equation[]) {
  const positions = new Set<string>();
  const argumentStart = /\bYVal\s*\(/g;
  for (const { expression } of steps) {
    for (const call of expression.matchAll(argumentStart)) {
      const start = call.index + call[0].length;
      let depth = 1;
      for (let i = start; i < expression.length; i++) {
        if (expression[i] === '(') depth++;
        if (expression[i] === ')' && --depth === 0) {
          const coordinate = expression.slice(start, i).replace(/^\s*\[[^\]]+\]\s*,/, '').trim();
          if (coordinate) positions.add(coordinate);
          break;
        }
      }
    }
  }
  return [...positions];
}

export function availableVariables(formula: Formula, step: number) {
  return [
    { name: formula.spectrumName ?? 'Spectrum', detail: i18n.t('workflows:formula.variables.inputSpectrum'), available: true },
    ...formula.numericVariables.map(({ name, unit }) => ({
      name,
      detail: unit
        ? i18n.t('workflows:formula.variables.sampleFieldWithUnit', { unit })
        : i18n.t('workflows:formula.variables.sampleField'),
      available: true,
    })),
    ...formula.steps.map(({ name }, index) => ({
      name,
      detail: i18n.t('workflows:formula.variables.stepDefinition', { index: index + 1 }),
      available: index < step,
    })),
  ];
}

export function renameReferences(formula: Formula, previous: string, name: string) {
  let count = 0;
  const token = `[${previous}]`;
  const steps = formula.steps.map(step => {
    if (!step.expression.includes(token)) return step;
    const parts = step.expression.split(token);
    count += parts.length - 1;
    return { ...step, expression: parts.join(`[${name}]`) };
  });
  return { formula: { ...formula, steps }, count };
}

export type TextRange = { start: number; end: number };
type Replacement = TextRange & { text: string; caret?: number };

export function bracketEdit(key: string, expression: string, { start, end }: TextRange): Replacement | undefined {
  if (key === '(' || key === '[') {
    const close = key === '(' ? ')' : ']';
    const selected = expression.slice(start, end);
    return { start, end, text: key + selected + close, caret: selected ? start + selected.length + 2 : start + 1 };
  }
  if ((key === ')' || key === ']') && start === end && expression[start] === key) {
    return { start, end, text: '', caret: start + 1 };
  }
  if (key === 'Backspace' && start === end && ['()', '[]'].includes(expression.slice(start - 1, start + 1))) {
    return { start: start - 1, end: end + 1, text: '' };
  }
}

export function completions(formula: Formula, step: number, expression: string, range: TextRange) {
  if (range.start !== range.end) return [];
  const prefix = expression.slice(0, range.start);
  const variable = /\[([\p{L}\p{Nd}_]*)$/u.exec(prefix);
  if (variable) {
    const end = range.end + (/^[\p{L}\p{Nd}_]*\]/u.exec(expression.slice(range.end))?.[0].length ?? 0);
    return availableVariables(formula, step).filter(item => item.available && formulaName.test(item.name) &&
      item.name.startsWith(variable[1])).map(({ name }) => ({
      start: variable.index, end, text: `[${name}]`, label: `[${name}]`,
    }));
  }
  const fn = /(?:^|[^\p{L}\p{Nd}_])([a-z]+)$/iu.exec(prefix);
  if (!fn) return [];
  const start = range.start - fn[1].length;
  const suffix = expression.slice(range.end);
  return formulaFunctions.filter(({ name }) => name.toLowerCase().startsWith(fn[1].toLowerCase()))
    .map(({ name, signature }) => suffix.startsWith('(')
      ? { start, end: range.end, text: name, caret: start + name.length + 1, label: signature }
      : { start, end: range.end, text: `${name}()`, caret: start + name.length + 1, label: signature });
}

export function activeFunction(expression: string, cursor: number) {
  const stack: (string | undefined)[] = [];
  for (const match of expression.slice(0, cursor).matchAll(/\[[^\]]*\]|([a-z]+)\s*\(|[()]/gi)) {
    if (match[0] === ')') stack.pop();
    else if (!match[0].startsWith('[')) stack.push(match[1]);
  }
  return stack.reverse().map(name => formulaFunctions.find(item => item.name === name)).find(Boolean);
}

export function nextName(formula: Formula, base: string) {
  const names = new Set(availableVariables(formula, 0).map(({ name }) => name));
  if (!names.has(base)) return base;
  let i = 2;
  while (names.has(`${base}${i}`)) i++;
  return `${base}${i}`;
}
