import type { components } from '../../infrastructure/http/generated/schema';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue } from './methodApi';

export type ThermalConfiguration = components['schemas']['MethodConfigurationThermalDenaturationMethodConfiguration'] & { methodType: 'ThermalDenaturation' };
export type ThermalStage = components['schemas']['MethodThermalRampStage'];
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
export type ThermalDraftRow = { id: string } & Record<ThermalField, string>;
export const thermalStagePath = (i: number, field: string) => `${thermalPath}[${i}].${field}`;

export function defaultThermalStage(): ThermalStage {
  return {
    id: crypto.randomUUID(), startTemperatureC: 25, targetTemperatureC: 95, rampRateCPerMin: 1,
    intervalTemperatureC: 1, toleranceTemperatureC: 0.2, waitSeconds: 0, holdSeconds: 0, cycles: 1,
  };
}

function durationDraft(seconds: number | null | undefined) {
  return seconds == null ? '' : String(seconds / 60);
}

export function thermalDraftFrom(stage: ThermalStage): ThermalDraftRow {
  const text = (value: number | null | undefined) => value == null ? '' : String(value);
  return {
    id: stage.id, startTemperatureC: text(stage.startTemperatureC), targetTemperatureC: text(stage.targetTemperatureC),
    rampRateCPerMin: text(stage.rampRateCPerMin), intervalTemperatureC: text(stage.intervalTemperatureC),
    toleranceTemperatureC: text(stage.toleranceTemperatureC), cycles: text(stage.cycles),
    waitSeconds: durationDraft(stage.waitSeconds), holdSeconds: durationDraft(stage.holdSeconds),
  };
}

export function appendThermalStage(rows: readonly ThermalDraftRow[]): readonly ThermalDraftRow[] {
  if (rows.length >= maxThermalStages) return rows;
  const last = rows.at(-1);
  return [...rows, last
    ? { ...last, id: crypto.randomUUID(), startTemperatureC: last.targetTemperatureC, targetTemperatureC: last.startTemperatureC }
    : thermalDraftFrom(defaultThermalStage())];
}

function readDecimal(raw: string, integer = false): number | null {
  if (parseNumberDraft(raw, { integer, allowScientificNotation: !integer }).status !== 'valid') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}

function invalid(field: string, message: string): MethodValidationIssue {
  return { field, message, code: 'InvalidThermalRampField', severity: 'error' };
}

export function readThermalWavelength(raw: string): { value: number | null; issues: MethodValidationIssue[] } {
  const value = readDecimal(raw);
  return value !== null && value >= 190 && value <= 1100
    ? { value, issues: [] }
    : { value: null, issues: [invalid(thermalWavelengthPath, '波长须为 190 到 1100 nm。')] };
}

export type CompleteThermalStage = ThermalStage & {
  startTemperatureC: number; intervalTemperatureC: number; toleranceTemperatureC: number;
  waitSeconds: number; holdSeconds: number; cycles: number;
};

export function readThermalDraft(rows: readonly ThermalDraftRow[], storedStages: readonly ThermalStage[] = []) {
  const issues: MethodValidationIssue[] = [];
  const stages: CompleteThermalStage[] = [];
  if (!rows.length || rows.length > maxThermalStages) {
    issues.push(invalid(thermalPath, '温度程序需要 1 到 100 个阶段。'));
    return { issues, stages };
  }
  const ids = new Set<string>();
  const storedById = new Map(storedStages.map(stage => [stage.id, stage]));
  rows.forEach((row, index) => {
    const issue = (field: string, message: string) => issues.push(invalid(thermalStagePath(index, field), `阶段 ${index + 1}：${message}`));
    const before = issues.length;
    if (!row.id || ids.has(row.id)) issue('id', '需要唯一阶段标识。');
    ids.add(row.id);
    const range = (field: ThermalField, min: number, max: number, message: string) => {
      const value = readDecimal(row[field], field === 'cycles');
      if (value === null || value < min || value > max) { issue(field, message); return null; }
      return value;
    };
    const start = range('startTemperatureC', -5, 100, '起始温度须为 -5 到 100 °C。');
    const end = range('targetTemperatureC', -5, 100, '终止温度须为 -5 到 100 °C。');
    const rate = range('rampRateCPerMin', 0, 100, '速率须大于 0 且不超过 100 °C/min。');
    if (rate === 0) issue('rampRateCPerMin', '速率须大于 0 °C/min。');
    const interval = range('intervalTemperatureC', 0, Infinity, '采点间隔须大于 0 °C。');
    if (interval === 0) issue('intervalTemperatureC', '采点间隔须大于 0 °C。');
    else if (interval !== null && start !== null && end !== null && interval > Math.abs(end - start))
      issue('intervalTemperatureC', '采点间隔不能超过升降温范围。');
    const tolerance = range('toleranceTemperatureC', 0.1, 2, '容差须为 0.1 到 2 °C。');
    if (tolerance !== null && interval !== null && interval > 0 && tolerance >= interval)
      issue('toleranceTemperatureC', '容差须小于采点间隔。');
    const wait = range('waitSeconds', 0, 60, '等待须为 0 到 60 分钟。');
    const hold = range('holdSeconds', 0, 60, '保温须为 0 到 60 分钟。');
    const cycles = range('cycles', 1, 100, '循环次数须为 1 到 100 的整数。');
    if (issues.length !== before || start === null || end === null || rate === null || interval === null
      || tolerance === null || wait === null || hold === null || cycles === null) return;
    const stored = storedById.get(row.id);
    // Do not round-trip unchanged stored seconds through the minutes display.
    const durationSeconds = (field: 'waitSeconds' | 'holdSeconds', minutes: number) => {
      const seconds = stored?.[field];
      return seconds != null && row[field] === durationDraft(seconds) ? seconds : minutes * 60;
    };
    stages.push({ id: row.id, startTemperatureC: start, targetTemperatureC: end, rampRateCPerMin: rate,
      intervalTemperatureC: interval, toleranceTemperatureC: tolerance,
      waitSeconds: durationSeconds('waitSeconds', wait), holdSeconds: durationSeconds('holdSeconds', hold), cycles });
  });
  return { issues, stages };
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
