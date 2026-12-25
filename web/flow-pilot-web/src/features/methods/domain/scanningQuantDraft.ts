import { i18n } from '../../../shared/i18n';
import { compareNumberDrafts, parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { peltierWireNumbers, type Peltier, type PeltierDecimalText } from './methodTemperature';
import { samplerWireNumbers } from './methodAutoSampler';
import { sipperWireNumbers } from './methodFluidics';
import type { CreateMethodPayload, MethodValidationIssue, SaveMethodDraftPayload, ValidateMethodPayload, WavelengthScanMethodDetail } from '../api/methodApi';

export type ScanningQuantConfiguration = Extract<CreateMethodPayload['configuration'], { methodType: 'ScanningQuant' }>;
export type ScanningQuantDecimalText = NonNullable<WavelengthScanMethodDetail['scanningQuantDecimalText']>;
export const quantPaths = {
  start: 'configuration.acquisition.startWavelengthNm', end: 'configuration.acquisition.endWavelengthNm',
  interval: 'configuration.acquisition.intervalNm', speed: 'configuration.acquisition.speedNmPerMin',
  componentName: 'configuration.quant.componentName', concentrationUnit: 'configuration.quant.concentrationUnit',
  ordinateMode: 'configuration.quant.ordinateMode', signalStartNm: 'configuration.quant.signalStartNm', signalEndNm: 'configuration.quant.signalEndNm',
  baselineMode: 'configuration.quant.baselineMode', basePoint1Nm: 'configuration.quant.basePoint1Nm', basePoint2Nm: 'configuration.quant.basePoint2Nm',
} as const;
export const legacyAnalyticalPath = 'configuration.analyticalWavelengthNm';
export const quantUnits = ['ng/µL', 'mg/mL', 'µg/mL', 'mg/L', 'mol/L', 'ppm', '%'] as const;
const bounds = { min: 190, max: 1100 };
const maxCoefficient = '79228162514264337593543950335';

export type ScanningQuantFields = {
  speedInput: string;
  legacyAnalyticalProjection?: string;
  componentName: string;
  concentrationUnit: string;
  ordinateMode: string;
  signalStartNm: string;
  signalEndNm: string;
  baselineMode: string;
  basePoint1Nm: string;
  basePoint2Nm: string;
};

export function defaultScanningQuant(model: string): ScanningQuantConfiguration {
  return {
    methodType: 'ScanningQuant', schemaVersion: 1, instrumentModel: model,
    acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 },
    analyticalWavelengthNm: 255,
    quant: { componentName: 'dsDNA', concentrationUnit: 'ng/µL', ordinateMode: 'PeakHeight',
      signalStartNm: '255', signalEndNm: '265', baselineMode: 'TwoPoint', basePoint1Nm: '230', basePoint2Nm: '320' },
  };
}

export function fieldsFromQuant(config: ScanningQuantConfiguration, exact?: ScanningQuantDecimalText | null): ScanningQuantFields {
  const q = config.quant;
  return {
    speedInput: exact?.speedNmPerMin ?? (shiftDecimal(String(config.acquisition.speedNmPerMin), 0) ?? String(config.acquisition.speedNmPerMin)),
    ...(exact ? { legacyAnalyticalProjection: exact.analyticalWavelengthNm } : {}),
    componentName: q?.componentName ?? '', concentrationUnit: q?.concentrationUnit ?? 'ng/µL',
    ordinateMode: q?.ordinateMode ?? 'Wavelength', signalStartNm: q?.signalStartNm ?? exact?.analyticalWavelengthNm ?? String(config.analyticalWavelengthNm),
    signalEndNm: q?.signalEndNm ?? '', baselineMode: q?.baselineMode ?? 'None',
    basePoint1Nm: q?.basePoint1Nm ?? '', basePoint2Nm: q?.basePoint2Nm ?? '',
  };
}

const labelKeys = {
  signalStartNm: 'methods:scanningQuant.draft.signalStart',
  signalEndNm: 'methods:scanningQuant.draft.signalEnd',
  basePoint1Nm: 'methods:scanningQuant.draft.basePoint1',
  basePoint2Nm: 'methods:scanningQuant.draft.basePoint2',
} as const;
type WavelengthKey = keyof typeof labelKeys;
const wavelengthKeys = Object.keys(labelKeys) as WavelengthKey[];

export function activeQuantWavelengths(value: ScanningQuantFields): Record<WavelengthKey, boolean> {
  return { signalStartNm: true, signalEndNm: value.ordinateMode !== 'Wavelength',
    basePoint1Nm: value.baselineMode !== 'None', basePoint2Nm: value.baselineMode === 'TwoPoint' };
}

function exactDecimal(raw: string, range?: typeof bounds): string | undefined {
  if (parseNumberDraft(raw, range).status !== 'valid') return undefined;
  const text = shiftDecimal(raw, 0);
  if (!text || text.startsWith('-')) return undefined;
  const [whole, fraction = ''] = text.split('.');
  const coefficient = (whole + fraction).replace(/^0+/u, '');
  return fraction.length > 28 || coefficient.length > 29 ||
    (coefficient.length === 29 && coefficient > maxCoefficient) ? undefined : text;
}

function continuousText(raw: string, range?: typeof bounds): string | undefined {
  const exact = exactDecimal(raw, range);
  return exact && Number(exact) > 0 ? exact : undefined;
}

export type ScanningQuantAcquisitionInputs = { startWavelengthInput: string; endWavelengthInput: string; intervalInput: string };

function readAcquisition(input: ScanningQuantAcquisitionInputs, speedInput: string) {
  return {
    start: continuousText(input.startWavelengthInput, bounds),
    end: continuousText(input.endWavelengthInput, bounds),
    interval: continuousText(input.intervalInput),
    speed: continuousText(speedInput),
  };
}

export function estimateScanningQuantAcquisition(input: ScanningQuantAcquisitionInputs, speedInput: string) {
  const { start, end, interval, speed } = readAcquisition(input, speedInput);
  if (!start || !end || start === end || !interval || !speed) return null;
  const scale = (decimal: string) => {
    const [whole, fraction = ''] = decimal.split('.');
    return BigInt(whole + fraction.padEnd(28, '0'));
  };
  const delta = scale(end) - scale(start);
  const span = delta < 0n ? -delta : delta;
  // The interval count uses the accepted decimal text, not the rounded numeric wire aliases.
  return { start, end, points: span / scale(interval) + 1n, seconds: Number(span) / Number(scale(speed)) * 60 };
}

const projectionKeys = ['startWavelengthNm', 'endWavelengthNm', 'intervalNm', 'speedNmPerMin', 'analyticalWavelengthNm'] as const;
export function hasConsistentQuantProjection(config: ScanningQuantConfiguration, input: unknown): input is ScanningQuantDecimalText {
  if (!input || typeof input !== 'object' || Object.keys(input).length !== projectionKeys.length) return false;
  const text = input as Record<string, unknown>;
  return projectionKeys.every(key => {
    const raw = text[key];
    const alias = key === 'analyticalWavelengthNm' ? config.analyticalWavelengthNm : config.acquisition[key];
    return typeof raw === 'string' && exactDecimal(raw) === raw && Number(raw) === alias;
  });
}

// Plain JSON sections; only the validated numeric lexemes below bypass Number spelling.
function objectWire(object: object, replacements: ReadonlyArray<readonly [string, string]>): string {
  return '{' + Object.entries(object).filter(([, value]) => value !== undefined).map(([key, value]) => {
    const raw = replacements.find(([name]) => name === key)?.[1];
    return JSON.stringify(key) + ':' + (raw ?? JSON.stringify(value));
  }).join(',') + '}';
}

function exceptionalPeltierWire(settings: Peltier, text?: PeltierDecimalText | null): string | undefined {
  const exceptional = peltierWireNumbers(settings, text);
  const ptck = settings.ptck;
  const rootRaw: [string, string][] = [...exceptional.root];
  if (ptck) {
    const ptckRaw: [string, string][] = [...exceptional.ptck];
    if (ptck.correction && exceptional.correction.length)
      ptckRaw.push(['correction', objectWire(ptck.correction, exceptional.correction)]);
    if (ptckRaw.length) rootRaw.push(['ptck', objectWire(ptck, ptckRaw)]);
  }
  return rootRaw.length ? objectWire(settings, rootRaw) : undefined;
}

export function serializeScanningQuantDraft(body: CreateMethodPayload | SaveMethodDraftPayload | ValidateMethodPayload): string {
  const { configuration } = body;
  const replacements: [string, string][] = [];
  const exact = body.scanningQuantDecimalText;
  if (configuration.methodType === 'ScanningQuant' && configuration.acquisition &&
      hasConsistentQuantProjection(configuration, exact)) {
    const { intervalNm, speedNmPerMin } = configuration.acquisition;
    // At Decimal.MaxValue a JS Number's default spelling exceeds the server's decimal range.
    const opticalRaw = [
      ...(exactDecimal(shiftDecimal(String(intervalNm), 0) ?? '') ? [] : [['intervalNm', exact.intervalNm] as const]),
      ...(exactDecimal(shiftDecimal(String(speedNmPerMin), 0) ?? '') ? [] : [['speedNmPerMin', exact.speedNmPerMin] as const]),
    ];
    if (opticalRaw.length) replacements.push(['acquisition', objectWire(configuration.acquisition, opticalRaw)]);
  }

  const accessories = configuration.accessories;
  if (accessories) {
    const raw: [string, string][] = [];
    const sipperRaw = sipperWireNumbers(accessories.sipper, body.sipperDecimalText);
    const samplerRaw = samplerWireNumbers(accessories.legacyAutoSampler, body.autoSamplerDecimalText);
    if (accessories.sipper && sipperRaw.length) raw.push(['sipper', objectWire(accessories.sipper, sipperRaw)]);
    if (accessories.legacyAutoSampler && samplerRaw.length) raw.push(['legacyAutoSampler', objectWire(accessories.legacyAutoSampler, samplerRaw)]);
    const peltierRaw = accessories.peltier && exceptionalPeltierWire(accessories.peltier, body.peltierDecimalText);
    if (peltierRaw) raw.push(['peltier', peltierRaw]);
    if (raw.length) replacements.push(['accessories', objectWire(accessories, raw)]);
  }

  return replacements.length ? objectWire(body, [['configuration', objectWire(configuration, replacements)]])
    : JSON.stringify(body);
}

export function parseScanningQuant(base: ScanningQuantConfiguration,
  range: ScanningQuantAcquisitionInputs,
  value: ScanningQuantFields,
): { configuration: ScanningQuantConfiguration | null; issues: MethodValidationIssue[]; decimalText?: ScanningQuantDecimalText } {
  const issues: MethodValidationIssue[] = [];
  const add = (field: string, message: string) => issues.push({ severity: 'error', field, code: 'InvalidScanningQuantField', message });
  const { start, end, interval, speed } = readAcquisition(range, value.speedInput);
  if (start === undefined) add(quantPaths.start, i18n.t('methods:scanningQuant.draft.invalidStart'));
  if (end === undefined || start === end) add(quantPaths.end, i18n.t('methods:scanningQuant.draft.invalidEnd'));
  if (interval === undefined) add(quantPaths.interval, i18n.t('methods:scanningQuant.draft.invalidInterval'));
  if (speed === undefined) add(quantPaths.speed, i18n.t('methods:scanningQuant.draft.invalidSpeed'));

  const typed = Boolean(base.quant) || value.ordinateMode !== 'Wavelength' || value.baselineMode !== 'None' ||
    Boolean(value.componentName.trim()) || value.concentrationUnit !== 'ng/µL' ||
    Boolean(value.signalEndNm || value.basePoint1Nm || value.basePoint2Nm);
  const componentName = value.componentName.trim();
  if (typed && value.componentName.includes('\0'))
    add(quantPaths.componentName, i18n.t('methods:scanningQuant.draft.componentNullChar'));
  else if (typed && (!componentName || componentName.length > 200))
    add(quantPaths.componentName, i18n.t('methods:scanningQuant.draft.componentLength'));
  const active = activeQuantWavelengths(value);
  const wavelengths = {} as Record<WavelengthKey, string | null>;
  const [lo, hi] = start && end ? ((compareNumberDrafts(start, end) ?? 0) < 0 ? [start, end] : [end, start]) : ['', ''];
  for (const key of wavelengthKeys) {
    const raw = value[key];
    const exact = exactDecimal(raw, bounds);
    wavelengths[key] = exact && raw.length <= 30 && /^\d+(?:\.\d+)?$/u.test(raw) ? raw : exact ?? null;
    if (active[key] && !exact)
      add(quantPaths[key], i18n.t('methods:scanningQuant.draft.invalidWavelength', { label: i18n.t(labelKeys[key]) }));
    else if (exact && active[key] && lo && lo !== hi &&
        ((compareNumberDrafts(exact, lo) ?? 0) < 0 || (compareNumberDrafts(exact, hi) ?? 0) > 0))
      add(quantPaths[key], i18n.t('methods:scanningQuant.draft.wavelengthOutOfRange', { label: i18n.t(labelKeys[key]), lo, hi }));
  }
  const signal = wavelengths.signalStartNm;
  if (active.signalEndNm && signal && wavelengths.signalEndNm && (compareNumberDrafts(signal, wavelengths.signalEndNm) ?? 0) >= 0)
    add(quantPaths.signalEndNm, i18n.t('methods:scanningQuant.draft.peakEndOrder'));
  const analytical = signal && continuousText(signal, bounds);
  if (signal && !analytical) add(quantPaths.signalStartNm, i18n.t('methods:scanningQuant.draft.analyticalUnsupported'));
  if (issues.length || !start || !end || !interval || !speed || !signal || !analytical) return { configuration: null, issues };

  const legacy = base.quant && value.legacyAnalyticalProjection &&
    compareNumberDrafts(base.quant.signalStartNm, signal) === 0 && Number(value.legacyAnalyticalProjection) === Number(signal)
    ? value.legacyAnalyticalProjection : analytical;
  const decimalText = { startWavelengthNm: start, endWavelengthNm: end, intervalNm: interval,
    speedNmPerMin: speed, analyticalWavelengthNm: legacy };
  return { issues, decimalText, configuration: {
    ...base,
    acquisition: { startWavelengthNm: Number(start), endWavelengthNm: Number(end), intervalNm: Number(interval), speedNmPerMin: Number(speed) },
    analyticalWavelengthNm: Number(legacy),
    quant: typed ? { ...base.quant, componentName, concentrationUnit: value.concentrationUnit,
      ordinateMode: value.ordinateMode, baselineMode: value.baselineMode, ...wavelengths, signalStartNm: signal } : undefined,
  } };
}

export function quantAfterSave(saved: ScanningQuantFields, working: ScanningQuantFields): ScanningQuantFields {
  const active = activeQuantWavelengths(working);
  const fields = { ...saved };
  for (const key of wavelengthKeys) if (!active[key] && !exactDecimal(working[key], bounds)) fields[key] = working[key];
  return fields;
}
