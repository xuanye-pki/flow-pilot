import type { components } from '../../infrastructure/http/generated/schema';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue } from './methodApi';
import { defaultCellChanger, physicalSlots, type MethodAccessories, type LinearCellChanger } from './methodAccessories';

type Schemas = components['schemas'];
export type Peltier = Schemas['MethodPeltierSettings'];
export type TemperatureCapability = Schemas['ReferenceTemperatureCapability'];
type Correction = Schemas['PtckTemperatureCorrection'];
export const TEMPERATURE_PATH = 'configuration.accessories.peltier';
export const SAMPLE_TEMPERATURE = 'targetTemperatureCOverride';

const correctionFields = ['startC', 'endC', 'intervalC', 'errorRangeC', 'rateCPerMin', 'holdMinutes', 'waitMinutes'] as const;
type CorrectionField = typeof correctionFields[number];
export type TemperatureField = 'targetTemperatureC' | 'ptck.errorRangeC' | `ptck.correction.${CorrectionField}`;
export type TemperatureDraftInputs = Partial<Record<TemperatureField, string>>;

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
  return active.flatMap((field) => raw[field] !== undefined && numericTemperature(raw[field]) === undefined ? [{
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
