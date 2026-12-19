import type { components } from '../../infrastructure/http/generated/schema';
import { parseNumberDraft, shiftDecimal, type NumberRules } from '../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue } from './methodApi';

export type ThermalConfiguration = components['schemas']['MethodConfigurationThermalDenaturationMethodConfiguration'] & { methodType: 'ThermalDenaturation' };
export type ThermalStage = components['schemas']['MethodThermalRampStage'];
export type ThermalDecimalText = components['schemas']['ThermalDecimalText'];
type ThermalRampDecimalText = components['schemas']['MethodThermalRampDecimalText'];
export const thermalModels = ['Lambda 365+', 'Lambda 365', 'Lambda 45'] as const;
export const supportsOfflineThermal = (model: string) => thermalModels.some(candidate => candidate === model);
export const thermalPath = 'configuration.ramp';
export const thermalWavelengthPath = 'configuration.wavelengthNm';
export const maxThermalStages = 100;
export const thermalColumns = [
  { field: 'startTemperatureC', label: '起始', units: '°C' },
  { field: 'targetTemperatureC', label: '终止', units: '°C' },
  { field: 'rampRateCPerMin', label: '速率', units: '°C/min' },
  { field: 'intervalTemperatureC', label: '采点间隔', units: '°C' },
  { field: 'toleranceTemperatureC', label: '容差', units: '°C' },
  { field: 'waitSeconds', label: '等待', units: 'min' },
  { field: 'holdSeconds', label: '保温', units: 'min' },
  { field: 'cycles', label: '循环次数', units: '' },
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
    : { text: null, value: null, issues: [invalid(thermalWavelengthPath, '波长须为 190 到 1100 nm。')] };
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
    issues.push(invalid(thermalPath, '温度程序需要 1 到 100 个阶段。'));
    return { issues, stages, decimalText };
  }
  const ids = new Set<string>();
  rows.forEach((row, index) => {
    const issue = (field: string, message: string) => issues.push(invalid(thermalStagePath(index, field), `阶段 ${index + 1}：${message}`));
    const before = issues.length;
    if (!row.id || ids.has(row.id)) issue('id', '需要唯一阶段标识。');
    ids.add(row.id);
    const range = (field: ThermalField, min: number, max: number, message: string) => {
      const value = normalizeThermalDecimal(row[field], { min, max, integer: field === 'cycles' });
      if (value === null) issue(field, message);
      return value;
    };
    const start = range('startTemperatureC', -5, 100, '起始温度须为 -5 到 100 °C。');
    const end = range('targetTemperatureC', -5, 100, '终止温度须为 -5 到 100 °C。');
    const rate = range('rampRateCPerMin', 0, 100, '速率须大于 0 且不超过 100 °C/min。');
    if (rate === '0') issue('rampRateCPerMin', '速率须大于 0 °C/min。');
    const interval = range('intervalTemperatureC', 0, Infinity, '采点间隔须大于 0 °C。');
    if (interval === '0') issue('intervalTemperatureC', '采点间隔须大于 0 °C。');
    // Server retains the existing CLR Decimal subtraction and is authoritative at this boundary.
    else if (interval !== null && start !== null && end !== null && Number(interval) > Math.abs(Number(end) - Number(start)))
      issue('intervalTemperatureC', '采点间隔不能超过升降温范围。');
    const tolerance = range('toleranceTemperatureC', 0.1, 2, '容差须为 0.1 到 2 °C。');
    if (tolerance !== null && interval !== null && interval !== '0' && scaledDecimal(tolerance) >= scaledDecimal(interval))
      issue('toleranceTemperatureC', '容差须小于采点间隔。');
    const wait = readDuration(row, 'waitSeconds');
    if (wait === null) issue('waitSeconds', '等待须为 0 到 60 分钟内的有效数值。');
    const hold = readDuration(row, 'holdSeconds');
    if (hold === null) issue('holdSeconds', '保温须为 0 到 60 分钟内的有效数值。');
    const cycles = range('cycles', 1, 100, '循环次数须为 1 到 100 的整数。');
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
