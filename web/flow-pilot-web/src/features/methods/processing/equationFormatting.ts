import type {
  MethodEquationConditionActionSchema,
  MethodEquationConditionSchema,
  MethodEquationDecimalSettingSchema,
  MethodEquationResultColumnSchema,
} from '../api/methodContractTypes';
import { colors } from '../../../shared/tokens/designTokens';

export type EquationResultColumn = MethodEquationResultColumnSchema;
export type EquationDecimalSetting = MethodEquationDecimalSettingSchema;
export type EquationCondition = MethodEquationConditionSchema;
export type EquationConditionAction = MethodEquationConditionActionSchema;
export type EquationColorKey = 'default' | 'teal' | 'blue' | 'amber' | 'rose' | 'violet';
export type ConditionFillTone = '' | 'positive' | 'information' | 'caution' | 'negative' | 'neutral';
export type ConditionOperator = '<>' | '<=' | '>=' | '<' | '>' | '=' | 'Between' | 'NotBetween';
export type ConditionActionType = 'None' | 'ReplaceWithText' | 'AddText' | 'StyleChangeOnly';

export const EQUATION_TEXT_COLORS: ReadonlyArray<{ key: EquationColorKey; label: string }> = [
  { key: 'default', label: 'Default' },
  { key: 'teal', label: 'Teal' },
  { key: 'blue', label: 'Blue' },
  { key: 'amber', label: 'Amber' },
  { key: 'rose', label: 'Rose' },
  { key: 'violet', label: 'Violet' },
];

export const CONDITION_FILL_TONES: ReadonlyArray<{ tone: ConditionFillTone; label: string }> = [
  { tone: '', label: 'None' },
  { tone: 'positive', label: 'Pass' },
  { tone: 'information', label: 'Info' },
  { tone: 'caution', label: 'Caution' },
  { tone: 'negative', label: 'Fail' },
  { tone: 'neutral', label: 'Neutral' },
];

export const CONDITION_OPERATORS: ReadonlyArray<{ value: ConditionOperator; label: string }> = [
  { value: '<>', label: '<> (Not equal)' },
  { value: '<=', label: '<= (Less or equal)' },
  { value: '>=', label: '>= (Greater or equal)' },
  { value: '<', label: '< (Less than)' },
  { value: '>', label: '> (Greater than)' },
  { value: '=', label: '= (Equal)' },
  { value: 'Between', label: 'Between' },
  { value: 'NotBetween', label: 'Not Between' },
];

export const CONDITION_ACTION_OPTIONS: ReadonlyArray<{ value: ConditionActionType; label: string }> = [
  { value: 'None', label: 'No formatting' },
  { value: 'ReplaceWithText', label: 'Replace result with text' },
  { value: 'AddText', label: 'Add text to result' },
  { value: 'StyleChangeOnly', label: 'Style change only' },
];

export const SIG_FIG_OPTIONS = Array.from({ length: 15 }, (_, i) => ({ value: i + 1, label: String(i + 1) }));
export const DEC_PLACE_OPTIONS = Array.from({ length: 16 }, (_, i) => ({ value: i, label: String(i) }));

export function resolveEquationTextColor(key: string | null | undefined, mode: 'light' | 'dark'): string {
  switch (key) {
    case 'teal': return mode === 'dark' ? colors.series.tealDark : colors.series.teal;
    case 'blue': return mode === 'dark' ? colors.series.blueDark : colors.series.blue;
    case 'amber': return mode === 'dark' ? colors.series.amberDark : colors.series.amber;
    case 'rose': return mode === 'dark' ? colors.series.roseDark : colors.series.rose;
    case 'violet': return mode === 'dark' ? colors.series.violetDark : colors.series.violet;
    default: return colors[mode].onSurface;
  }
}

export function normalizeConditionTone(value: string | null | undefined): ConditionFillTone {
  switch (value) {
    case 'positive':
    case 'information':
    case 'caution':
    case 'negative':
    case 'neutral':
      return value;
    default:
      return '';
  }
}

export function resolveConditionSurface(tone: string | null | undefined, mode: 'light' | 'dark'): string {
  const normalized = normalizeConditionTone(tone);
  return normalized ? colors[mode].statusSurface[normalized] : '';
}

export function resolveConditionAccent(tone: string | null | undefined, mode: 'light' | 'dark'): string {
  const normalized = normalizeConditionTone(tone);
  return normalized ? colors[mode].status[normalized] : '';
}

export function defaultEquationResult(fallbackName: string): EquationResultColumn {
  return {
    columnName: fallbackName.trim().slice(0, 64) || 'Result',
    unit: null,
    color: 'default',
    decimalSetting: { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 4 },
  };
}

export function defaultEquationCondition(): EquationCondition {
  return {
    targetVariable: '',
    operator: '<>',
    value1: '',
    value2: null,
    trueAction: { actionType: 'None', extra: null, applyToRow: false, fillColor: '' },
    falseAction: { actionType: 'None', extra: null, applyToRow: false, fillColor: '' },
  };
}

export function sameEquationResult(
  left?: EquationResultColumn | null,
  right?: EquationResultColumn | null,
): boolean {
  if (left === right) return true;
  if (!left || !right) return false;
  return left.columnName === right.columnName &&
    (left.unit ?? null) === (right.unit ?? null) &&
    (left.color ?? 'default') === (right.color ?? 'default') &&
    (left.decimalSetting?.mode ?? 'DecimalPlace') === (right.decimalSetting?.mode ?? 'DecimalPlace') &&
    (left.decimalSetting?.significantFigure ?? 4) === (right.decimalSetting?.significantFigure ?? 4) &&
    (left.decimalSetting?.decimalPlace ?? 4) === (right.decimalSetting?.decimalPlace ?? 4);
}

function sameConditionAction(left: EquationConditionAction, right: EquationConditionAction): boolean {
  return left.actionType === right.actionType &&
    (left.extra ?? null) === (right.extra ?? null) &&
    Boolean(left.applyToRow) === Boolean(right.applyToRow) &&
    (left.fillColor ?? '') === (right.fillColor ?? '');
}

export function sameEquationCondition(
  left?: EquationCondition | null,
  right?: EquationCondition | null,
): boolean {
  if (left === right) return true;
  if (!left || !right) return false;
  return (left.targetVariable ?? '') === (right.targetVariable ?? '') &&
    left.operator === right.operator &&
    (left.value1 ?? '') === (right.value1 ?? '') &&
    (left.value2 ?? '') === (right.value2 ?? '') &&
    sameConditionAction(left.trueAction, right.trueAction) &&
    sameConditionAction(left.falseAction, right.falseAction);
}

export function formatEquationDisplayNumber(value: number, setting?: EquationDecimalSetting | null): string {
  if (Object.is(value, -0)) return '-0';
  if (!Number.isFinite(value)) return '—';
  if (!setting) return String(value);
  if (setting.mode === 'SignificantFigure') {
    const figures = Math.max(1, Math.min(15, Math.trunc(setting.significantFigure)));
    return Number(value.toPrecision(figures)).toString();
  }
  const places = Math.max(0, Math.min(15, Math.trunc(setting.decimalPlace)));
  return value.toFixed(places);
}

function resolveConditionValue(
  raw: string | null | undefined,
  currentValue: number,
  currentVarName: string | undefined,
  variables?: Readonly<Record<string, number | undefined>>,
): number | undefined {
  const trimmed = raw?.trim() ?? '';
  if (!trimmed) return undefined;
  const parsed = Number(trimmed);
  if (Number.isFinite(parsed)) return parsed;
  if (currentVarName && trimmed.toLowerCase() === currentVarName.trim().toLowerCase()) return currentValue;
  if (variables) {
    const key = Object.keys(variables).find((k) => k.trim().toLowerCase() === trimmed.toLowerCase());
    if (key !== undefined && variables[key] !== undefined && Number.isFinite(variables[key])) return variables[key];
  }
  return undefined;
}

export type ConditionEvaluationResult = {
  active: boolean;
  text: string;
  fillTone: ConditionFillTone;
  applyToRow: boolean;
};

/**
 * Formats a real server-evaluated Equation preview value according to its conditional rule.
 */
export function evaluateEquationCondition(
  condition: EquationCondition | null | undefined,
  formattedValue: string,
  currentValue: number,
  currentVarName?: string,
  variables?: Readonly<Record<string, number | undefined>>,
): ConditionEvaluationResult {
  const fallback: ConditionEvaluationResult = { active: false, text: formattedValue, fillTone: '', applyToRow: false };
  if (!condition || !condition.targetVariable?.trim() || !Number.isFinite(currentValue)) return fallback;

  const lhs = resolveConditionValue(condition.targetVariable, currentValue, currentVarName, variables);
  const v1 = resolveConditionValue(condition.value1, currentValue, currentVarName, variables);
  if (lhs === undefined || v1 === undefined) return fallback;

  let matched: boolean;
  if (condition.operator === 'Between' || condition.operator === 'NotBetween') {
    const v2 = resolveConditionValue(condition.value2, currentValue, currentVarName, variables);
    if (v2 === undefined) return fallback;
    const low = Math.min(v1, v2);
    const high = Math.max(v1, v2);
    const inRange = lhs >= low && lhs <= high;
    matched = condition.operator === 'Between' ? inRange : !inRange;
  } else {
    const eq = Math.abs(lhs - v1) < 1e-9;
    switch (condition.operator) {
      case '=': matched = eq; break;
      case '<>': matched = !eq; break;
      case '<': matched = lhs < v1; break;
      case '<=': matched = lhs <= v1 || eq; break;
      case '>': matched = lhs > v1; break;
      case '>=': matched = lhs >= v1 || eq; break;
      default: return fallback;
    }
  }

  const branch = matched ? condition.trueAction : condition.falseAction;
  if (branch.actionType === 'None') return fallback;
  const extra = branch.extra?.trim() ?? '';
  const text = branch.actionType === 'ReplaceWithText'
    ? (extra || formattedValue)
    : branch.actionType === 'AddText'
      ? (extra ? `${formattedValue} ${extra}` : formattedValue)
      : formattedValue;
  const fillTone = normalizeConditionTone(branch.fillColor);
  return {
    active: true,
    text,
    fillTone,
    applyToRow: Boolean(branch.applyToRow) && Boolean(fillTone),
  };
}
