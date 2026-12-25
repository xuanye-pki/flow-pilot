import { i18n } from '../../../shared/i18n';
import { numberIssueText, parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import type { CreateMethodPayload, MethodValidationIssue } from '../api/methodApi';

export type TimeDriveConfiguration = Extract<CreateMethodPayload['configuration'], { methodType: 'TimeDrive' }>;
type Rate = NonNullable<TimeDriveConfiguration['rate']>;
export type TimeDriveDecimalText = { field: string; text: string };
export const timeFields = ['wavelengthNm', 'durationSeconds', 'intervalSeconds', 'responseSeconds'] as const;
export const rateFields = ['startSeconds', 'endSeconds', 'endpointSeconds', 'baselineStartSeconds', 'baselineEndSeconds',
  'enzymeFactor', 'substrateMolarMass', 'substratePathLengthCm', 'substrateExtinction'] as const;
export type TimeField = typeof timeFields[number] | `rate.${typeof rateFields[number]}`;
export type TimeUnit = 's' | 'min' | 'h';
const unitScale = { s: 1, min: 60, h: 3600 } as const;
export const timePath = (field: string) => `configuration.${field}`;
export const supportedEndpoint = (value: string) => ['Automatic', 'Manual', 'BaselineCorrected'].includes(value);

const rateDefaults = {
  startSeconds: 0, endSeconds: 60, endpointSeconds: 60, baselineStartSeconds: 0, baselineEndSeconds: 10,
  enzymeFactor: 1, substrateMolarMass: 1, substratePathLengthCm: 1, substrateExtinction: 1,
  enzymeName: 'Enzyme', enzymeUnit: 'U/L', substrateName: 'Substrate', substrateUnit: 'mg/L',
};
const textLimits = { enzymeName: 120, enzymeUnit: 40, substrateName: 120, substrateUnit: 40 } as const;
export type RateTextField = keyof typeof textLimits;
export const textProblem = (field: RateTextField, value: string) =>
  value.includes('\0') || value.length > textLimits[field]
    ? i18n.t('methods:timeDrive.draft.textLimit', { max: textLimits[field] }) : undefined;
const maxCoefficient = 79228162514264337593543950335n;

export const defaultTimeDrive = (instrumentModel: string): TimeDriveConfiguration => ({
  methodType: 'TimeDrive', schemaVersion: 1, instrumentModel, wavelengthNm: 340, durationSeconds: 600,
  intervalSeconds: 10, responseSeconds: 0.5, durationDisplayUnit: 's', rate: { mode: 'Slope', startSeconds: 0, endSeconds: 60 },
});

export interface TimeDriveFields extends Record<RateTextField, string> {
  values: Record<TimeField, string>;
  savedExact: Partial<Record<TimeField, string>>;
  durationInput: string;
  durationDisplayUnit?: TimeUnit;
  rateMode?: string;
  endpointMode?: string;
  useBaseline: boolean;
  calculateEnzyme: boolean;
  calculateSubstrate: boolean;
}

function exactDecimal(raw: string): string | null {
  const value = shiftDecimal(raw.trim(), 0);
  if (value === null) return null;
  const [whole, fraction = ''] = value.replace(/^-/, '').split('.');
  const coefficient = (whole + fraction).replace(/^0+(?=\d)/u, '');
  return fraction.length <= 28 && coefficient.length <= 29 && BigInt(coefficient) <= maxCoefficient ? value : null;
}

function numericSettings(config: TimeDriveConfiguration): [TimeField, number][] {
  const values: [TimeField, number][] = timeFields.map(field => [field, config[field]]);
  rateFields.forEach(field => {
    const value = config.rate?.[field];
    if (value != null) values.push([`rate.${field}`, value]);
  });
  return values;
}

export function consistentTimeDriveProjection(config: TimeDriveConfiguration, projection?: readonly TimeDriveDecimalText[] | null) {
  if (!Array.isArray(projection)) return false;
  const texts = new Map<string, string>();
  for (const item of projection) {
    if (!item || typeof item.field !== 'string' || typeof item.text !== 'string' || texts.has(item.field)) return false;
    texts.set(item.field, item.text);
  }
  const values = numericSettings(config);
  return texts.size === values.length && values.every(([field, value]) => {
    const exact = texts.get(field);
    return exact !== undefined && exactDecimal(exact) === exact && Number(exact) === value;
  });
}

export function durationInUnit(seconds: string, unit: TimeUnit): string {
  return unit === 's' ? seconds : String(Number((Number(seconds) / unitScale[unit]).toPrecision(12)));
}

export function timeDriveFieldsFromConfiguration(config: TimeDriveConfiguration, projection?: readonly TimeDriveDecimalText[] | null): TimeDriveFields {
  const text = new Map(projection?.map(item => [item.field, item.text]));
  const savedExact = Object.fromEntries(numericSettings(config).map(([field, value]) =>
    [field, text.get(field) ?? String(value)])) as Partial<Record<TimeField, string>>;
  const values = { ...savedExact } as Record<TimeField, string>;
  for (const field of rateFields) values[`rate.${field}`] ??= String(rateDefaults[field]);
  const unit = config.durationDisplayUnit === 'min' || config.durationDisplayUnit === 'h' || config.durationDisplayUnit === 's'
    ? config.durationDisplayUnit : undefined;
  const rate = config.rate;
  return {
    values, savedExact, durationInput: durationInUnit(values.durationSeconds, unit ?? 's'), durationDisplayUnit: unit,
    rateMode: rate?.mode, endpointMode: rate?.endpointMode ?? undefined, useBaseline: rate?.useBaseline ?? false,
    calculateEnzyme: rate?.calculateEnzyme ?? false, calculateSubstrate: rate?.calculateSubstrate ?? false,
    enzymeName: rate?.enzymeName ?? rateDefaults.enzymeName, enzymeUnit: rate?.enzymeUnit ?? rateDefaults.enzymeUnit,
    substrateName: rate?.substrateName ?? rateDefaults.substrateName, substrateUnit: rate?.substrateUnit ?? rateDefaults.substrateUnit,
  };
}

function scaleDecimal(value: string): bigint {
  const [whole, fraction = ''] = value.replace(/^-/, '').split('.');
  return BigInt(whole + fraction.padEnd(28, '0')) * (value.startsWith('-') ? -1n : 1n);
}

export function editDuration(fields: TimeDriveFields, input: string): TimeDriveFields {
  const value = shiftDecimal(input.trim(), 0);
  let seconds = input;
  if (value !== null) {
    const [whole, fraction = ''] = value.split('.');
    const coefficient = BigInt(whole + fraction) * BigInt(unitScale[fields.durationDisplayUnit ?? 's']);
    seconds = shiftDecimal(coefficient.toString(), -fraction.length) ?? input;
  }
  return { ...fields, durationInput: input, values: { ...fields.values, durationSeconds: seconds } };
}

export function changeTimeUnit(fields: TimeDriveFields, selected: TimeUnit): TimeDriveFields {
  const seconds = exactDecimal(fields.values.durationSeconds);
  return seconds === null ? fields : { ...fields, durationDisplayUnit: selected, durationInput: durationInUnit(seconds, selected) };
}

export function readTimeSchedule(fields: TimeDriveFields, native: boolean) {
  const duration = exactDecimal(fields.values.durationSeconds);
  const interval = exactDecimal(fields.values.intervalSeconds);
  if (duration === null || interval === null ||
      parseNumberDraft(interval, { min: native ? 0.05 : 1, max: native ? 60 : 100 }).status !== 'valid') return null;
  const end = scaleDecimal(duration);
  const step = scaleDecimal(interval);
  if (end < 2n * step || end >= 59990n * step) return null;
  return { count: Number(end / step) + 1, duration: Number(duration), interval: Number(interval), end, step };
}

type TimeSchedule = NonNullable<ReturnType<typeof readTimeSchedule>>;

export function rateTime(raw: string) {
  const exact = exactDecimal(raw);
  return exact === null ? null : scaleDecimal(exact);
}

export function readRateWindow(startText: string, endText: string, schedule: TimeSchedule | null, minimum: number,
  duration = schedule?.end) {
  const start = rateTime(startText), end = rateTime(endText);
  if (start === null || end === null || start < 0n || end < 0n) return { status: 'invalid-input' } as const;
  if (duration !== undefined && start > duration) return { status: 'start-outside' } as const;
  if (end <= start || duration !== undefined && end > duration) return { status: 'invalid-end' } as const;
  if (!schedule) return { status: 'no-schedule' } as const;
  // Neither a rounded UI thumb nor a synthetic interpolation is a scheduled point.
  const first = Number((start + schedule.step - 1n) / schedule.step);
  const last = Number(end / schedule.step);
  const count = Math.max(0, last - first + 1);
  return { status: count < minimum ? 'too-few' : 'valid', start, end, first, last, count } as const;
}

export function activeRateFields(fields: TimeDriveFields) {
  const slope = fields.rateMode === 'Slope', endpoint = fields.rateMode === 'Endpoint';
  return { slope, endpoint, baseline: slope && fields.useBaseline || endpoint && fields.endpointMode === 'BaselineCorrected',
    manual: endpoint && fields.endpointMode === 'Manual', enzyme: slope && fields.calculateEnzyme,
    substrate: endpoint && fields.calculateSubstrate };
}

export function readTimeDriveDraft(fields: TimeDriveFields, base: TimeDriveConfiguration) {
  const issues: MethodValidationIssue[] = [];
  const decimalText: TimeDriveDecimalText[] = [];
  function error(field: string, message: string) {
    issues.push({ field: timePath(field), code: 'InvalidTimeDriveSetting', message, severity: 'error' });
  }
  function numeric(field: TimeField, active: boolean, min?: number, max?: number) {
    const rules = { required: true, allowScientificNotation: true, min, max };
    const exact = exactDecimal(fields.values[field]);
    const parsed = parseNumberDraft(fields.values[field].trim(), rules);
    if (active && (exact === null || parsed.status !== 'valid')) {
      error(field, parsed.status === 'invalid' ? numberIssueText(parsed.issue, rules) : i18n.t('methods:timeDrive.draft.precisionExceeded'));
      return undefined;
    }
    const value = !active && (exact === null || exact === String(rateDefaults[field.slice(5) as keyof typeof rateDefaults]) &&
      fields.savedExact[field] === undefined) ? fields.savedExact[field] : exact;
    if (value == null) return undefined;
    decimalText.push({ field, text: value });
    return Number(value);
  }
  const scaled = (field: TimeField) => rateTime(fields.values[field]);

  const native = base.instrumentModel === 'Lambda 35 Peak';
  const wavelengthNm = numeric('wavelengthNm', true, 190, 1100);
  const durationSeconds = numeric('durationSeconds', true);
  const intervalSeconds = numeric('intervalSeconds', true, native ? 0.05 : 1, native ? 60 : 100);
  const responseSeconds = numeric('responseSeconds', true);
  const schedule = readTimeSchedule(fields, native);
  const duration = scaled('durationSeconds');
  const durationBound = duration !== null && duration > 0n ? duration : undefined;
  if (durationSeconds !== undefined) {
    if (durationSeconds <= 0)
      error('durationSeconds', i18n.t('methods:timeDrive.draft.durationPositive'));
    else if (intervalSeconds !== undefined && !schedule)
      error('durationSeconds', i18n.t('methods:timeDrive.draft.pointCountRange'));
  }
  if (responseSeconds !== undefined && (responseSeconds <= 0 || intervalSeconds !== undefined &&
      scaled('responseSeconds')! > scaled('intervalSeconds')!))
    error('responseSeconds', i18n.t('methods:timeDrive.draft.responseRange'));

  const active = activeRateFields(fields);
  let rate: Rate | undefined;
  if (fields.rateMode !== undefined) {
    if (!['None', 'Slope', 'Endpoint'].includes(fields.rateMode)) error('rate.mode', i18n.t('methods:timeDrive.draft.invalidRateMode'));
    if (fields.endpointMode !== undefined && !supportedEndpoint(fields.endpointMode))
      error('rate.endpointMode', i18n.t('methods:timeDrive.draft.invalidEndpointMode'));
    for (const field of Object.keys(textLimits) as RateTextField[]) {
      const problem = textProblem(field, fields[field]);
      const required = field.startsWith('enzyme') ? active.enzyme : active.substrate;
      if (problem) error(`rate.${field}`, problem);
      else if (required && !fields[field].trim()) error(`rate.${field}`, i18n.t('methods:timeDrive.draft.requiredResultText'));
    }
    const text = (field: RateTextField, enabled: boolean) =>
      enabled || fields[field] !== rateDefaults[field] ? fields[field] : base.rate?.[field];
    rate = {
      mode: fields.rateMode, endpointMode: fields.endpointMode ?? (active.endpoint ? 'Automatic' : undefined),
      startSeconds: numeric('rate.startSeconds', active.slope, 0), endSeconds: numeric('rate.endSeconds', active.slope, 0),
      endpointSeconds: numeric('rate.endpointSeconds', active.manual, 0), useBaseline: fields.useBaseline || undefined,
      baselineStartSeconds: numeric('rate.baselineStartSeconds', active.baseline, 0),
      baselineEndSeconds: numeric('rate.baselineEndSeconds', active.baseline, 0),
      calculateEnzyme: fields.calculateEnzyme || undefined, enzymeFactor: numeric('rate.enzymeFactor', active.enzyme, 0.000001, 100000),
      enzymeName: text('enzymeName', active.enzyme), enzymeUnit: text('enzymeUnit', active.enzyme),
      calculateSubstrate: fields.calculateSubstrate || undefined,
      substrateMolarMass: numeric('rate.substrateMolarMass', active.substrate, 1, 10000000),
      substratePathLengthCm: numeric('rate.substratePathLengthCm', active.substrate, 0.1, 100),
      substrateExtinction: numeric('rate.substrateExtinction', active.substrate, 0, 1000000),
      substrateName: text('substrateName', active.substrate), substrateUnit: text('substrateUnit', active.substrate),
    };

    function window(start: TimeField, end: TimeField, minimum: number) {
      const { status } = readRateWindow(fields.values[start], fields.values[end], schedule, minimum, durationBound);
      if (status === 'start-outside') error(start, i18n.t('methods:timeDrive.draft.startOutside'));
      else if (status === 'invalid-end') {
        const startBoundary = scaled(start), endBoundary = scaled(end);
        const reversed = startBoundary !== null && endBoundary !== null && durationBound !== undefined &&
          endBoundary >= 0n && endBoundary <= startBoundary && startBoundary <= durationBound;
        error(reversed ? start : end, i18n.t(reversed ? 'methods:timeDrive.draft.startBeforeEnd' : 'methods:timeDrive.draft.endAfterStart'));
      }
      else if (status === 'too-few')
        error(end, i18n.t(minimum === 2 ? 'methods:timeDrive.draft.slopeMinPoints' : 'methods:timeDrive.draft.baselineMinPoints'));
    }
    if (active.slope) window('rate.startSeconds', 'rate.endSeconds', 2);
    if (active.baseline) window('rate.baselineStartSeconds', 'rate.baselineEndSeconds', 1);
    const endpointSeconds = active.manual ? scaled('rate.endpointSeconds') : null;
    if (endpointSeconds !== null && durationBound !== undefined && endpointSeconds > durationBound)
      error('rate.endpointSeconds', i18n.t('methods:timeDrive.draft.endpointOutside'));
    if (active.substrate && rate.substrateExtinction === 0) error('rate.substrateExtinction', i18n.t('methods:timeDrive.draft.extinctionPositive'));
  }

  const configuration: TimeDriveConfiguration = { ...base, wavelengthNm: wavelengthNm ?? base.wavelengthNm,
    durationSeconds: durationSeconds ?? base.durationSeconds, intervalSeconds: intervalSeconds ?? base.intervalSeconds,
    responseSeconds: responseSeconds ?? base.responseSeconds, durationDisplayUnit: fields.durationDisplayUnit, rate };
  return { configuration, decimalText, issues };
}

function formatCoefficient(coefficient: bigint, scale: number): string {
  if (scale === 0) return String(coefficient);
  const digits = String(coefficient).padStart(scale + 1, '0');
  return `${digits.slice(0, -scale)}.${digits.slice(-scale)}`.replace(/\.?0+$/u, '');
}

export const scheduledTime = (step: bigint, index: number) => formatCoefficient(step * BigInt(index), 28);

export function scheduledBoundary(step: bigint, index: number, direction: 'floor' | 'ceil' | 'exact'): string | null {
  const exact = scheduledTime(step, index);
  if (exactDecimal(exact) !== null) return exact;
  if (direction === 'exact') return null;
  const timestamp = step * BigInt(index);
  for (let scale = 27; scale >= 0; scale--) {
    const quantum = 10n ** BigInt(28 - scale);
    const coefficient = (timestamp + (direction === 'ceil' ? quantum - 1n : 0n)) / quantum;
    if (coefficient <= maxCoefficient) return formatCoefficient(coefficient, scale);
  }
  return null;
}
