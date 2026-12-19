import type { components } from '../../infrastructure/http/generated/schema';
import { parseNumberDraft, shiftDecimal } from '../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue } from './methodApi';
import type { SampleRow } from './methodSampleTemplate';
import { inheritsTargetTemperature } from './methodTemperature';

type Schemas = components['schemas'];
export type SipperSettings = Schemas['MethodSipperSettings'];
export type StirrerSettings = Schemas['MethodStirrerSettings'];
export type FluidicsCapability = Schemas['ReferenceFluidicsCapability'];
type RowSipper = Schemas['MethodSampleSipper'];
export const SIPPER_PATH = 'configuration.accessories.sipper';
export const STIRRER_PATH = 'configuration.accessories.stirrer';
export const sipperTimingFields = ['fillSeconds', 'purgeSeconds', 'delaySeconds'] as const;
const sipperDecimalFields = [...sipperTimingFields, 'pumpSpeedRpm'] as const;
export type SipperValue = typeof sipperDecimalFields[number];
export type SipperDrafts = Partial<Record<SipperValue, string>>;
export type SipperDecimalText = Schemas['SipperDecimalText'];

export function defaultSipper(capability?: FluidicsCapability | null): SipperSettings {
  return { enabled: false, flush: true, promptBeforeFlushing: false, fillSeconds: 2, purgeSeconds: 2, delaySeconds: 2,
    ...(capability?.sipperPumpSpeed ? { pumpSpeedRpm: 100 } : {}) };
}

export const defaultStirrer: StirrerSettings = { enabled: false, speed: 'High' };

export const sipperRowColumns = [
  { field: 'fillSecondsOverride', methodField: 'fillSeconds', title: 'Sipper 吸样时间', aliases: ['Fill Time [Sipper]', 'sipperFill'] },
  { field: 'purgeSecondsOverride', methodField: 'purgeSeconds', title: 'Sipper 冲洗／归位时间', aliases: ['Flush/Return Time [Sipper]', 'sipperPurge'] },
  { field: 'delaySecondsOverride', methodField: 'delaySeconds', title: 'Sipper 延迟时间', aliases: ['Delay Time [Sipper]', 'sipperDelay'] },
] as const;
type RowSipperField = typeof sipperRowColumns[number]['field'];
export const sipperColumnId = (field: RowSipperField) => `sipper.${field}`;

export function sipperRowField(id: string): RowSipperField | undefined {
  if (!id.startsWith('sipper.')) return undefined;
  const field = id.slice('sipper.'.length);
  return sipperRowColumns.find(column => column.field === field)?.field;
}

export function sipperRawNumber(text: string, min: number, max: number): number | undefined {
  return text.length <= 64 && parseNumberDraft(text, { min, max, allowScientificNotation: true }).status === 'valid'
    ? Number(text) : undefined;
}

export function sipperDefaultText(raw: string, min?: number, max?: number): string | undefined {
  if (raw.length > 64 || parseNumberDraft(raw, { min, max, allowScientificNotation: true }).status !== 'valid') return;
  const canonical = shiftDecimal(raw, 0);
  if (!canonical) return;
  const [whole, fractional = ''] = canonical.replace(/^-/, '').split('.');
  const coefficient = (whole + fractional).replace(/^0+/u, '');
  if (fractional.length > 28 || coefficient.length > 29 ||
      (coefficient.length === 29 && coefficient > '79228162514264337593543950335')) return;
  return canonical;
}

export function consistentSipperProjection(settings: SipperSettings | null | undefined,
  projection: unknown): projection is SipperDecimalText | undefined | null {
  const fields = sipperDecimalFields.filter(field => settings?.[field] != null);
  if (!fields.length) return projection == null;
  if (!projection || typeof projection !== 'object' || Array.isArray(projection)) return false;
  const values = projection as Record<string, unknown>;
  if (Object.keys(values).some(key => !sipperDecimalFields.some(field => field === key))) return false;
  return sipperDecimalFields.every(field => {
    const alias = settings?.[field], text = values[field];
    return alias == null ? text == null : typeof text === 'string' && sipperDefaultText(text) === text && Number(text) === alias;
  });
}

export function sipperTextForSettings(settings: SipperSettings | null | undefined,
  accepted?: SipperDecimalText | null): SipperDecimalText | undefined {
  const text: SipperDecimalText = {};
  for (const field of sipperDecimalFields) {
    const value = settings?.[field];
    if (value == null) continue;
    const previous = accepted?.[field];
    const exact = previous != null && Number(previous) === value ? previous : sipperDefaultText(String(value));
    if (exact !== undefined) text[field] = exact;
  }
  return Object.keys(text).length ? text : undefined;
}

// Only legacy dormant values can have JS spellings outside the CLR decimal range.
export function sipperWireNumbers(settings: SipperSettings | null | undefined, text?: SipperDecimalText | null) {
  if (!text || !consistentSipperProjection(settings, text)) return [];
  return sipperDecimalFields.flatMap(field => {
    const alias = settings?.[field], exact = text[field];
    return alias != null && exact != null && sipperDefaultText(String(alias)) === undefined
      ? [[field, exact] as const] : [];
  });
}

export function sipperDraftIssues(settings: SipperSettings | null | undefined, raw: SipperDrafts | undefined): MethodValidationIssue[] {
  if (!settings?.enabled || !raw) return [];
  // Only the frozen Server editor capability mounts the RPM input. The instrument model is fixed for this editor session.
  return sipperDecimalFields.flatMap((field) => {
    const input = raw[field];
    const pump = field === 'pumpSpeedRpm';
    if (input === undefined || sipperDefaultText(input, pump ? 0.01 : 0, pump ? 100 : 9999) !== undefined) return [];
    return [{ field: `${SIPPER_PATH}.${field}`, severity: 'error', code: 'InvalidSipperNumber', message: '请输入有效的 Sipper 参数。' }];
  });
}

export function sipperPasteValue(raw: string): string | undefined {
  const text = raw.trim();
  if (inheritsTargetTemperature(text)) return '';
  return sipperRawNumber(text, 0, 9999) !== undefined ? text : undefined;
}

export function sampleSipperValue(row: SampleRow, field: RowSipperField): string {
  return row.sipper?.[field] ?? '';
}

export function withSipperRowValue(row: SampleRow, field: RowSipperField, raw: string): RowSipper {
  return { ...row.sipper, [field]: inheritsTargetTemperature(raw) ? null : raw };
}

export function activeSipper(settings: SipperSettings | null | undefined, capability: FluidicsCapability | null | undefined) {
  return capability?.sipperAvailable && settings?.enabled ? settings : undefined;
}
