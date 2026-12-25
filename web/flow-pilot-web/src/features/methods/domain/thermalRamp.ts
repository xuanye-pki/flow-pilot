import { i18n } from '../../../shared/i18n';
import type {
  MethodConfigurationThermalDenaturationSchema,
  MethodThermalRampDecimalTextSchema,
  MethodThermalRampStageSchema,
  ThermalDecimalTextSchema,
} from '../api/methodContractTypes';
import { parseNumberDraft, shiftDecimal, type NumberRules } from '../../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue } from '../api/methodApi';

export type ThermalConfiguration = MethodConfigurationThermalDenaturationSchema & { methodType: 'ThermalDenaturation' };
export type ThermalStage = MethodThermalRampStageSchema;
export type ThermalDecimalText = ThermalDecimalTextSchema;
type ThermalRampDecimalText = MethodThermalRampDecimalTextSchema;
export const thermalModels = ['Lambda 365+', 'Lambda 365'] as const;
export const supportsOfflineThermal = (model: string) => thermalModels.some(candidate => candidate === model);
export const thermalPath = 'configuration.ramp';
export const thermalWavelengthPath = 'configuration.wavelengthNm';
export const maxThermalStages = 100;
export const thermalColumns = [
  { field: 'startTemperatureC', get label() { return i18n.t('methods:thermalRamp.columns.startTemperatureC'); }, units: '°C' },
  { field: 'targetTemperatureC', get label() { return i18n.t('methods:thermalRamp.columns.targetTemperatureC'); }, units: '°C' },
  { field: 'rampRateCPerMin', get label() { return i18n.t('methods:thermalRamp.columns.rampRateCPerMin'); }, units: '°C/min' },
  { field: 'intervalTemperatureC', get label() { return i18n.t('methods:thermalRamp.columns.intervalTemperatureC'); }, units: '°C' },
  { field: 'toleranceTemperatureC', get label() { return i18n.t('methods:thermalRamp.columns.toleranceTemperatureC'); }, units: '°C' },
  { field: 'waitSeconds', get label() { return i18n.t('methods:thermalRamp.columns.waitSeconds'); }, units: 'min' },
  { field: 'holdSeconds', get label() { return i18n.t('methods:thermalRamp.columns.holdSeconds'); }, units: 'min' },
  { field: 'cycles', get label() { return i18n.t('methods:thermalRamp.columns.cycles'); }, units: '' },
] as const;
export type ThermalField = typeof thermalColumns[number]['field'];
type DurationField = 'waitSeconds' | 'holdSeconds';
export type ThermalDraftRow = { id: string; savedSeconds?: Partial<Record<DurationField, string>> } & Record<ThermalField, string>;
const decimalStageFields = ['startTemperatureC', 'targetTemperatureC', 'rampRateCPerMin', 'intervalTemperatureC',
  'toleranceTemperatureC', 'waitSeconds', 'holdSeconds'] as const;
export const thermalStagePath = (i: number, field: string) => `${thermalPath}[${i}].${field}`;

export function defaultThermalStage(): ThermalStage {
  return {
    id: crypto.randomUUID(), startTemperatureC: 25, targetTemperatureC: 95, rampRateCPerMin: 1,
    intervalTemperatureC: 1, toleranceTemperatureC: 0.2, waitSeconds: 0, holdSeconds: 0, cycles: 1,
  };
}

const durationDraft = (seconds: string | undefined) => seconds === undefined ? '' : String(Number(seconds) / 60);

function normalizeThermalDecimal(raw: string, rules: NumberRules = {}): string | null {
  if (parseNumberDraft(raw, { ...rules, allowScientificNotation: !rules.integer }).status !== 'valid') return null;
  const canonical = shiftDecimal(raw, 0);
  if (canonical === null) return null;
  const [whole, fraction = ''] = canonical.replace(/^-/, '').split('.');
  const coefficient = (whole + fraction).replace(/^0+/u, '');
  return fraction.length > 28 || coefficient.length > 29 ||
    (coefficient.length === 29 && coefficient > '79228162514264337593543950335') ? null : canonical;
}

export function consistentThermalProjection(config: ThermalConfiguration, projection?: ThermalDecimalText | null) {
  const matches = (text: unknown, value: number | null | undefined) => value == null
    ? text == null : typeof text === 'string' && normalizeThermalDecimal(text) === text && Number(text) === value;
  if (!projection || !Array.isArray(projection.ramp) || projection.ramp.length !== config.ramp.length ||
      !matches(projection.wavelengthNm, config.wavelengthNm)) return false;
  if (config.wavelengths != null) {
    if (projection.wavelengths != null) {
      if (!Array.isArray(projection.wavelengths) || projection.wavelengths.length !== config.wavelengths.length) return false;
      const waveById = new Map<string, string>();
      for (const item of projection.wavelengths) {
        if (!item || typeof item.id !== 'string' || !item.id || waveById.has(item.id)) return false;
        waveById.set(item.id, item.text);
      }
      if (!config.wavelengths.every(wave => wave != null && waveById.has(wave.id) && matches(waveById.get(wave.id), wave.wavelengthNm))) {
        return false;
      }
    }
  } else if (projection.wavelengths != null) {
    return false;
  }
  const byId = new Map<string, ThermalRampDecimalText>();
  for (const row of projection.ramp) {
    if (!row || typeof row.id !== 'string' || !row.id || byId.has(row.id)) return false;
    byId.set(row.id, row);
  }
  return config.ramp.every(row => {
    if (!row) return false;
    const exact = byId.get(row.id);
    return byId.delete(row.id) && exact !== undefined &&
      decimalStageFields.every(field => matches(exact[field], row[field]));
  });
}

export function thermalDraftFrom(stage: ThermalStage, exact?: ThermalRampDecimalText): ThermalDraftRow {
  const text = (field: typeof decimalStageFields[number]) => exact?.[field] ?? String(stage[field] ?? '');
  const seconds = (field: DurationField) => exact?.[field] ??
    (stage[field] == null ? undefined : shiftDecimal(String(stage[field]), 0) ?? undefined);
  const savedSeconds = { waitSeconds: seconds('waitSeconds'), holdSeconds: seconds('holdSeconds') };
  return {
    id: stage.id, startTemperatureC: text('startTemperatureC'), targetTemperatureC: text('targetTemperatureC'),
    rampRateCPerMin: text('rampRateCPerMin'), intervalTemperatureC: text('intervalTemperatureC'),
    toleranceTemperatureC: text('toleranceTemperatureC'), cycles: String(stage.cycles ?? ''),
    waitSeconds: durationDraft(savedSeconds.waitSeconds), holdSeconds: durationDraft(savedSeconds.holdSeconds), savedSeconds,
  };
}

export function appendThermalStage(rows: readonly ThermalDraftRow[]): readonly ThermalDraftRow[] {
  if (rows.length >= maxThermalStages) return rows;
  const last = rows.at(-1);
  return [...rows, last
    ? { ...last, id: crypto.randomUUID(), startTemperatureC: last.targetTemperatureC, targetTemperatureC: last.startTemperatureC, savedSeconds: undefined }
    : thermalDraftFrom(defaultThermalStage())];
}

function invalid(field: string, message: string): MethodValidationIssue {
  return { field, message, code: 'InvalidThermalRampField', severity: 'error' };
}

export function readThermalWavelength(raw: string) {
  const text = normalizeThermalDecimal(raw, { min: 190, max: 1100 });
  return text !== null ? { text, value: Number(text), issues: [] }
    : { text: null, value: null, issues: [invalid(thermalWavelengthPath, i18n.t('methods:thermalRamp.draft.invalidWavelength'))] };
}

export type CompleteThermalStage = ThermalStage & {
  startTemperatureC: number; intervalTemperatureC: number; toleranceTemperatureC: number;
  waitSeconds: number; holdSeconds: number; cycles: number;
};

function scaledDecimal(text: string) {
  const [whole, fraction = ''] = text.split('.');
  return BigInt(whole + fraction.padEnd(28, '0'));
}

function readDuration(row: ThermalDraftRow, field: DurationField) {
  const saved = row.savedSeconds?.[field];
  // The display in minutes cannot represent every saved duration exactly, even in decimal.
  if (saved !== undefined && row[field] === durationDraft(saved)) return normalizeThermalDecimal(saved, { min: 0, max: 3600 });
  const raw = row[field];
  if (parseNumberDraft(raw, { min: 0, max: 60, allowScientificNotation: true }).status !== 'valid') return null;
  const minutes = shiftDecimal(raw, 0);
  if (minutes === null) return null;
  const [whole, fraction = ''] = minutes.split('.');
  const seconds = shiftDecimal((BigInt(whole + fraction) * 60n).toString(), -fraction.length);
  return seconds === null ? null : normalizeThermalDecimal(seconds, { min: 0, max: 3600 });
}

export function readThermalDraft(rows: readonly ThermalDraftRow[]) {
  const issues: MethodValidationIssue[] = [];
  const stages: CompleteThermalStage[] = [];
  const decimalText: ThermalRampDecimalText[] = [];
  if (!rows.length || rows.length > maxThermalStages) {
    issues.push(invalid(thermalPath, i18n.t('methods:thermalRamp.draft.invalidStageCount')));
    return { issues, stages, decimalText };
  }
  const ids = new Set<string>();
  rows.forEach((row, index) => {
    const issue = (field: string, message: string) =>
      issues.push(invalid(thermalStagePath(index, field), i18n.t('methods:thermalRamp.draft.stagePrefix', { index: index + 1, message })));
    const before = issues.length;
    if (!row.id || ids.has(row.id)) issue('id', i18n.t('methods:thermalRamp.draft.uniqueId'));
    ids.add(row.id);
    const range = (field: ThermalField, min: number, max: number, message: string) => {
      const value = normalizeThermalDecimal(row[field], { min, max, integer: field === 'cycles' });
      if (value === null) issue(field, message);
      return value;
    };
    const start = range('startTemperatureC', -5, 100, i18n.t('methods:thermalRamp.draft.invalidStart'));
    const end = range('targetTemperatureC', -5, 100, i18n.t('methods:thermalRamp.draft.invalidEnd'));
    const rate = range('rampRateCPerMin', 0, 100, i18n.t('methods:thermalRamp.draft.invalidRate'));
    if (rate === '0') issue('rampRateCPerMin', i18n.t('methods:thermalRamp.draft.ratePositive'));
    const interval = range('intervalTemperatureC', 0, Infinity, i18n.t('methods:thermalRamp.draft.intervalPositive'));
    if (interval === '0') issue('intervalTemperatureC', i18n.t('methods:thermalRamp.draft.intervalPositive'));
    // Server retains the existing CLR Decimal subtraction and is authoritative at this boundary.
    else if (interval !== null && start !== null && end !== null && Number(interval) > Math.abs(Number(end) - Number(start)))
      issue('intervalTemperatureC', i18n.t('methods:thermalRamp.draft.intervalExceedsSpan'));
    const tolerance = range('toleranceTemperatureC', 0.1, 2, i18n.t('methods:thermalRamp.draft.invalidTolerance'));
    if (tolerance !== null && interval !== null && interval !== '0' && scaledDecimal(tolerance) >= scaledDecimal(interval))
      issue('toleranceTemperatureC', i18n.t('methods:thermalRamp.draft.toleranceLessThanInterval'));
    const wait = readDuration(row, 'waitSeconds');
    if (wait === null) issue('waitSeconds', i18n.t('methods:thermalRamp.draft.invalidWait'));
    const hold = readDuration(row, 'holdSeconds');
    if (hold === null) issue('holdSeconds', i18n.t('methods:thermalRamp.draft.invalidHold'));
    const cycles = range('cycles', 1, 100, i18n.t('methods:thermalRamp.draft.invalidCycles'));
    if (issues.length !== before || start === null || end === null || rate === null || interval === null
      || tolerance === null || wait === null || hold === null || cycles === null) return;
    decimalText.push({ id: row.id, startTemperatureC: start, targetTemperatureC: end, rampRateCPerMin: rate,
      intervalTemperatureC: interval, toleranceTemperatureC: tolerance, waitSeconds: wait, holdSeconds: hold });
    stages.push({ id: row.id, startTemperatureC: Number(start), targetTemperatureC: Number(end), rampRateCPerMin: Number(rate),
      intervalTemperatureC: Number(interval), toleranceTemperatureC: Number(tolerance),
      waitSeconds: Number(wait), holdSeconds: Number(hold), cycles: Number(cycles) });
  });
  return { issues, stages, decimalText };
}

// A preview of the configured time/temperature program, not of a physical run.
export function thermalCurve(stages: readonly CompleteThermalStage[]): [minutes: number, temperatureC: number][] {
  const points: [number, number][] = [];
  let time = 0;
  let previous = stages[0]?.startTemperatureC;
  for (const stage of stages) {
    const { startTemperatureC: start, targetTemperatureC: end, rampRateCPerMin: rate } = stage;
    for (let index = 0; index < stage.cycles; index++) {
      time += Math.abs((previous ?? start) - start) / rate;
      points.push([time, start]);
      if (stage.waitSeconds) points.push([time += stage.waitSeconds / 60, start]);
      time += Math.abs(end - start) / rate;
      points.push([time, end]);
      if (stage.holdSeconds) points.push([time += stage.holdSeconds / 60, end]);
      previous = end;
    }
  }
  return Number.isFinite(time) ? points : [];
}
