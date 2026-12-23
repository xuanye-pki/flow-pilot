import { i18n } from '../../i18n';

export interface NumberRules {
  min?: number;
  max?: number;
  integer?: boolean;
  required?: boolean;
  allowNegative?: boolean;
  allowScientificNotation?: boolean;
}

type NumberIssue = 'required' | 'incomplete' | 'invalid' | 'notation' | 'negative' | 'integer' | 'representation' | 'min' | 'max';

interface Decimal {
  sign: -1 | 0 | 1;
  digits: string;
  order: number;
}

type NumberDraftResult = { status: 'empty' } | { status: 'invalid'; issue: NumberIssue }
  | { status: 'valid'; decimal: Decimal };

const completeDecimal = /^([+-]?)(?:(\d+)(?:\.(\d+))?|\.(\d+))(?:[eE]([+-]?\d+))?$/u;
const incompleteDecimal = /^(?:[+-]?\.?|[+-]?\d+\.|[+-]?(?:\d+(?:\.\d+)?|\.\d+)[eE][+-]?)$/u;

function readDecimal(match: RegExpExecArray): Decimal {
  const [, sign, whole = '', fraction, fractionOnly = '', exponent = '0'] = match;
  const raw = whole + (fraction ?? fractionOnly);
  const first = raw.search(/[1-9]/u);
  if (first === -1) return { sign: 0, digits: '0', order: 0 };
  return {
    sign: sign === '-' ? -1 : 1,
    digits: raw.slice(first).replace(/0+$/u, ''),
    order: Number(exponent) + whole.length - first - 1,
  };
}

function compareDecimals(left: Decimal, right: Decimal): number {
  if (left.sign !== right.sign) return left.sign - right.sign;
  if (left.sign === 0) return 0;
  const absoluteComparison = left.order - right.order || (left.digits === right.digits ? 0 : left.digits < right.digits ? -1 : 1);
  return absoluteComparison === 0 ? 0 : left.sign * absoluteComparison;
}

export function parseNumberDraft(text: string, rules: NumberRules = {}): NumberDraftResult {
  if (!text) return rules.required ? { status: 'invalid', issue: 'required' } : { status: 'empty' };
  if (!rules.allowScientificNotation && /[eE]/u.test(text)
    && (completeDecimal.test(text) || incompleteDecimal.test(text))) return { status: 'invalid', issue: 'notation' };
  const match = completeDecimal.exec(text);
  if (!match) return { status: 'invalid', issue: incompleteDecimal.test(text) ? 'incomplete' : 'invalid' };
  const decimal = readDecimal(match);
  // Check the supported magnitude separately from exact comparisons of the draft digits.
  const approximate = Number(text);
  if (!Number.isFinite(approximate) || (approximate === 0 && decimal.sign !== 0)) return { status: 'invalid', issue: 'representation' };
  if (rules.allowNegative === false && decimal.sign < 0) return { status: 'invalid', issue: 'negative' };
  if (rules.integer && decimal.order < decimal.digits.length - 1) return { status: 'invalid', issue: 'integer' };
  if (rules.min !== undefined && Number.isFinite(rules.min)
    && compareDecimals(decimal, readDecimal(completeDecimal.exec(String(rules.min))!)) < 0) return { status: 'invalid', issue: 'min' };
  if (rules.max !== undefined && Number.isFinite(rules.max)
    && compareDecimals(decimal, readDecimal(completeDecimal.exec(String(rules.max))!)) > 0) return { status: 'invalid', issue: 'max' };
  return { status: 'valid', decimal };
}

export function numberIssueText(issue: NumberIssue, rules: NumberRules): string {
  switch (issue) {
    case 'required': return i18n.t('common:number.required');
    case 'incomplete': return i18n.t('common:number.incomplete');
    case 'invalid': return i18n.t('common:number.invalid');
    case 'notation': return i18n.t('common:number.notation');
    case 'negative': return i18n.t('common:number.negative');
    case 'integer': return i18n.t('common:number.integer');
    case 'representation': return i18n.t('common:number.representation');
    case 'min': return i18n.t('common:number.min', { min: rules.min });
    case 'max': return i18n.t('common:number.max', { max: rules.max });
  }
}

export function compareNumberDrafts(left: string, right: string, rules: NumberRules = {}): number | undefined {
  const a = parseNumberDraft(left, rules);
  const b = parseNumberDraft(right, rules);
  return a.status === 'valid' && b.status === 'valid' ? compareDecimals(a.decimal, b.decimal) : undefined;
}

export function shiftDecimal(text: string, places: number): string | null {
  const parsed = parseNumberDraft(text, { allowScientificNotation: true });
  if (parsed.status !== 'valid' || !Number.isSafeInteger(places)) return null;
  const { sign, digits, order } = parsed.decimal;
  if (sign === 0) return '0';
  const point = order + places + 1;
  if (point < -323 || point > 309) return null;
  const shifted = point <= 0 ? `0.${'0'.repeat(-point)}${digits}`
    : point >= digits.length ? digits.padEnd(point, '0') : `${digits.slice(0, point)}.${digits.slice(point)}`;
  const result = sign < 0 ? `-${shifted}` : shifted;
  return parseNumberDraft(result).status === 'valid' ? result : null;
}
