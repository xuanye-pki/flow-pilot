import type { components } from '../../infrastructure/http/generated/schema';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import { accessoryDefaultText } from './methodAccessoryDecimals';
import type { MethodValidationIssue } from './methodApi';
import { defaultCellChanger, physicalSlots, type MethodAccessories, type LinearCellChanger } from './methodAccessories';

type Schemas = components['schemas'];
export type Peltier = Schemas['MethodPeltierSettings'];
export type TemperatureCapability = Schemas['ReferenceTemperatureCapability'];
type Correction = Schemas['PtckTemperatureCorrection'];
export type PeltierDecimalText = Schemas['PeltierDecimalText'];
export const TEMPERATURE_PATH = 'configuration.accessories.peltier';
export const SAMPLE_TEMPERATURE = 'targetTemperatureCOverride';

const correctionFields = ['startC', 'endC', 'intervalC', 'errorRangeC', 'rateCPerMin', 'holdMinutes', 'waitMinutes'] as const;
type CorrectionField = typeof correctionFields[number];
export type TemperatureField = 'targetTemperatureC' | 'ptck.errorRangeC' | `ptck.correction.${CorrectionField}`;
export type TemperatureDraftInputs = Partial<Record<TemperatureField, string>>;

const temperatureFields: readonly TemperatureField[] = [
  'targetTemperatureC', 'ptck.errorRangeC', ...correctionFields.map(field => `ptck.correction.${field}` as const),
];

function temperatureValue(settings: Peltier | null | undefined, field: TemperatureField) {
  if (field === 'targetTemperatureC') return settings?.targetTemperatureC;
  if (field === 'ptck.errorRangeC') return settings?.ptck?.errorRangeC;
  return settings?.ptck?.correction?.[field.slice('ptck.correction.'.length) as CorrectionField];
}

function projectedText(text: PeltierDecimalText | null | undefined, field: TemperatureField) {
  if (field === 'targetTemperatureC') return text?.targetTemperatureC;
  if (field === 'ptck.errorRangeC') return text?.ptck?.errorRangeC;
  return text?.ptck?.correction?.[field.slice('ptck.correction.'.length) as CorrectionField];
}

function exactNode(node: unknown, keys: readonly string[]) {
  return Boolean(node) && typeof node === 'object' && !Array.isArray(node) && Object.keys(node!).every(key => keys.includes(key));
}

export function consistentPeltierProjection(settings: Peltier | null | undefined,
  projection: unknown): projection is PeltierDecimalText | undefined | null {
  const correctionExists = correctionFields.some(field => settings?.ptck?.correction?.[field] != null);
  const ptckExists = settings?.ptck?.errorRangeC != null || correctionExists;
  if (settings?.targetTemperatureC == null && !ptckExists) return projection == null;
  if (!exactNode(projection, ['targetTemperatureC', 'ptck'])) return false;
  const text = projection as PeltierDecimalText;
  if (ptckExists ? !exactNode(text.ptck, ['errorRangeC', 'correction']) : text.ptck != null) return false;
  if (correctionExists ? !exactNode(text.ptck?.correction, correctionFields) : text.ptck?.correction != null) return false;
  return temperatureFields.every(field => {
    const value = temperatureValue(settings, field), exact = projectedText(text, field);
    return value == null ? exact == null : typeof exact === 'string' && accessoryDefaultText(exact) === exact && Number(exact) === value;
  });
}

export function peltierProjectionInputs(text: PeltierDecimalText | null | undefined): TemperatureDraftInputs | undefined {
  if (!text) return;
  const fields: TemperatureDraftInputs = {};
  for (const field of temperatureFields) {
    const exact = projectedText(text, field);
    if (exact != null) fields[field] = exact;
  }
  return fields;
}

export function peltierTextForSettings(settings: Peltier | null | undefined,
  accepted?: TemperatureDraftInputs): PeltierDecimalText | undefined {
  const read = (field: TemperatureField) => {
    const alias = temperatureValue(settings, field);
    if (alias == null) return;
    const existing = accepted?.[field];
    return existing != null && Number(existing) === alias ? existing : accessoryDefaultText(String(alias));
  };
  const targetTemperatureC = read('targetTemperatureC');
  const errorRangeC = read('ptck.errorRangeC');
  const correction: NonNullable<NonNullable<PeltierDecimalText['ptck']>['correction']> = {};
  for (const field of correctionFields) {
    const exact = read(`ptck.correction.${field}`);
    if (exact !== undefined) correction[field] = exact;
  }
  const exactCorrection = Object.keys(correction).length ? correction : undefined;
  const ptck = errorRangeC !== undefined || exactCorrection ? { errorRangeC, correction: exactCorrection } : undefined;
  return targetTemperatureC !== undefined || ptck ? { targetTemperatureC, ptck } : undefined;
}

// The active precise rate and dormant leaves can reach CLR decimal bounds.
export function peltierWireNumbers(settings: Peltier | null | undefined, text?: PeltierDecimalText | null) {
  const root: Array<['targetTemperatureC', string]> = [];
  const ptck: Array<['errorRangeC', string]> = [];
  const correction: Array<[CorrectionField, string]> = [];
  if (text && consistentPeltierProjection(settings, text)) {
    for (const field of temperatureFields) {
      const alias = temperatureValue(settings, field), exact = projectedText(text, field);
      if (alias == null || exact == null || accessoryDefaultText(String(alias)) !== undefined) continue;
      if (field === 'targetTemperatureC') root.push([field, exact]);
      else if (field === 'ptck.errorRangeC') ptck.push(['errorRangeC', exact]);
      else correction.push([field.slice('ptck.correction.'.length) as CorrectionField, exact]);
    }
  }
  return { root, ptck, correction };
}

export const defaultTemperatureCorrection: Correction = {
  startC: 30, endC: 90, intervalC: 5, errorRangeC: 0.5, probe: 'Probe 1', precise: false, rateCPerMin: 5, holdMinutes: 3, waitMinutes: 10,
};
export function defaultPeltier(kind: string): Peltier {
  return { enabled: false, kind, targetTemperatureC: 25, ...(kind === 'PTCK' ? {
    ptck: { errorRangeC: 0.5, monitor: 'Block', displayBlock: true, displayProbe1: false,
      displayProbe2: false, predicted: false, correction: defaultTemperatureCorrection },
  } : { routine: { temperatureControl: true, externalProbe: false } }) };
}

export function numericTemperature(raw: string): number | undefined {
  return raw.length <= 64 && parseNumberDraft(raw, { allowScientificNotation: true }).status === 'valid'
    ? Number(raw) : undefined;
}

export function inheritsTargetTemperature(raw: string) {
  return ['', 'default', '默认'].includes(raw.trim().toLowerCase());
}

export function sampleTargetValue(raw: string): string | null | undefined {
  const text = raw.trim();
  if (inheritsTargetTemperature(text)) return null;
  const n = numericTemperature(text);
  return n !== undefined && n >= -5 && n <= 100 ? text : undefined;
}

export function routineTarget(peltier: Peltier | null | undefined): number | null | undefined {
  return peltier?.enabled && peltier.kind === 'Routine' && peltier.routine?.temperatureControl
    ? peltier.targetTemperatureC ?? null : undefined;
}

export function temperatureDraftIssues(settings: Peltier | null | undefined, raw: TemperatureDraftInputs | undefined): MethodValidationIssue[] {
  if (!settings?.enabled || !raw) return [];
  const active: TemperatureField[] = [];
  if (settings.kind === 'Routine' && settings.routine?.temperatureControl) active.push('targetTemperatureC');
  if (settings.kind === 'PTCK') {
    active.push('targetTemperatureC', 'ptck.errorRangeC');
    if (settings.ptck?.predicted) {
      const fields = settings.ptck.correction?.precise ? correctionFields : correctionFields.slice(0, 4);
      active.push(...fields.map((field): TemperatureField => `ptck.correction.${field}`));
    }
  }
  return active.flatMap((field) => raw[field] !== undefined && accessoryDefaultText(raw[field]) === undefined ? [{
    field: `${TEMPERATURE_PATH}.${field}`, severity: 'error', code: 'InvalidTemperatureNumber', message: '请输入有效的温控参数。',
  }] : []);
}

export function withTemperatureNumber(peltier: Peltier, key: TemperatureField, value: number | undefined): Peltier {
  if (value === undefined) return peltier;
  if (key === 'targetTemperatureC') return { ...peltier, targetTemperatureC: value };
  if (!peltier.ptck) return peltier;
  if (key === 'ptck.errorRangeC') return { ...peltier, ptck: { ...peltier.ptck, errorRangeC: value } };
  const field = key.slice('ptck.correction.'.length) as CorrectionField;
  return { ...peltier, ptck: { ...peltier.ptck, correction: {
    ...(peltier.ptck.correction ?? defaultTemperatureCorrection), [field]: value,
  } } };
}

function holderCount(changer: LinearCellChanger, count: number): LinearCellChanger {
  const slots = physicalSlots(count);
  return { ...changer, slotCount: count, enabledSlots: slots,
    autozeroCell: slots.includes(changer.autozeroCell ?? 0) ? changer.autozeroCell : 1 };
}

export function changePeltier(accessories: MethodAccessories | null | undefined, next: Peltier,
  capability: TemperatureCapability, baseCounts: readonly number[]): MethodAccessories {
  if (next.kind !== 'PTCK' || !!accessories?.peltier?.enabled === next.enabled)
    return { ...accessories, peltier: next };
  const previous = accessories?.linearCellChanger ?? defaultCellChanger(baseCounts);
  const count = next.enabled ? capability.linkedCellChangerSlotCounts[0] : defaultCellChanger(baseCounts).slotCount;
  if (!count) return { ...accessories, peltier: next };
  return { ...accessories, peltier: next,
    linearCellChanger: holderCount({ ...previous, enabled: next.enabled || previous.enabled }, count) };
}

export function changeTemperatureHolder(accessories: MethodAccessories | null | undefined, next: LinearCellChanger,
  baseCounts: readonly number[]): MethodAccessories {
  const peltier = accessories?.peltier;
  if (peltier?.enabled && peltier.kind === 'PTCK' && !next.enabled) {
    return { ...accessories, peltier: { ...peltier, enabled: false },
      linearCellChanger: holderCount(next, defaultCellChanger(baseCounts).slotCount) };
  }
  return { ...accessories, linearCellChanger: next };
}
