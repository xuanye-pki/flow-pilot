import { i18n } from '../../../shared/i18n';
import type {
  AutoSamplerDecimalTextSchema,
  LegacyAutoSamplerSettingsSchema,
  MethodSampleAutoSamplerSchema,
  ReferenceAutoSamplerCapabilitySchema,
} from '../api/methodContractTypes';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import { accessoryDefaultText } from './methodAccessoryDecimals';
import type { MethodValidationIssue } from '../api/methodApi';
import { inheritsTargetTemperature } from './methodTemperature';
import type { SampleRow, SampleTemplate } from './methodSampleTemplate';

export type AutoSampler = LegacyAutoSamplerSettingsSchema;
export type AutoSamplerCapability = ReferenceAutoSamplerCapabilitySchema;
type RowSampler = MethodSampleAutoSamplerSchema;
export const AUTO_SAMPLER_PATH = 'configuration.accessories.legacyAutoSampler';
export const SAMPLER_VALUES = ['probeDepthMm', 'fillSeconds', 'purgeSeconds', 'delaySeconds'] as const;
export type SamplerValue = typeof SAMPLER_VALUES[number];
export type SamplerDraftInputs = Partial<Record<SamplerValue, string>>;
export type AutoSamplerDecimalText = AutoSamplerDecimalTextSchema;
export const samplerRowColumns = [
  { field: 'position', get title() { return i18n.t('methods:autoSampler.columns.position'); }, aliases: ['Position [AutoSampler]', 'asSampleCell', 'AutoSampler Position'] },
  { field: 'returnPosition', get title() { return i18n.t('methods:autoSampler.columns.returnPosition'); }, aliases: ['Return Position [AutoSampler]', 'asReturnCell'] },
  { field: 'probeDepthMmOverride', get title() { return i18n.t('methods:autoSampler.columns.probeDepthMmOverride'); }, aliases: ['Probe Depth [AutoSampler]', 'asProbeDepth'], unit: 'mm' },
  { field: 'fillSecondsOverride', get title() { return i18n.t('methods:autoSampler.columns.fillSecondsOverride'); }, aliases: ['Fill Time [AutoSampler]', 'asSampleFill'], unit: 's' },
  { field: 'purgeSecondsOverride', get title() { return i18n.t('methods:autoSampler.columns.purgeSecondsOverride'); }, aliases: ['Flush/Return Time [AutoSampler]', 'asSamplePurge'], unit: 's' },
  { field: 'delaySecondsOverride', get title() { return i18n.t('methods:autoSampler.columns.delaySecondsOverride'); }, aliases: ['Delay Time [AutoSampler]', 'asSampleDelay'], unit: 's' },
] as const;
type RowField = typeof samplerRowColumns[number]['field'];
export const samplerColumnId = (field: RowField) => `autoSampler.${field}`;
export function samplerRowField(id: string): RowField | undefined {
  if (!id.startsWith('autoSampler.')) return undefined;
  const field = id.slice('autoSampler.'.length);
  return samplerRowColumns.find((column) => column.field === field)?.field;
}

export function defaultAutoSampler(): AutoSampler {
  return { enabled: false, model: 'S23', trayPositions: 60, autozeroPosition: 1, probeDepthMm: 130,
    flush: true, fillSeconds: 2, purgeSeconds: 2, delaySeconds: 2 };
}

export function changeSamplerTray(settings: AutoSampler, change: Partial<AutoSampler>, capability: AutoSamplerCapability): AutoSampler {
  const next = { ...settings, ...change };
  const trays = capability.models.find(({ model }) => model === next.model)?.trayPositions;
  if (!trays?.length) return next;
  if (!trays.includes(next.trayPositions ?? 0)) next.trayPositions = trays[0];
  if (!next.autozeroPosition || next.autozeroPosition < 1 || next.autozeroPosition > (next.trayPositions ?? 0)) next.autozeroPosition = 1;
  return next;
}

export interface SamplerLayout {
  positions: string[];
  returns: string[];
  minDepth: number;
  maxDepth: number;
  minTime: number;
  maxTime: number;
}

export function samplerLayout(settings: AutoSampler | null | undefined, capability: AutoSamplerCapability | null | undefined): SamplerLayout | undefined {
  if (!settings?.enabled || !capability || settings.flush == null) return;
  const { model, trayPositions: count, autozeroPosition: zero } = settings;
  if (count == null || zero == null || !Number.isInteger(zero) || zero < 1 || zero > count ||
      !capability.models.some((item) => item.model === model && item.trayPositions.includes(count))) return;
  const positions = Array.from({ length: count }, (_, i) => i + 1).filter((position) => position !== zero).map(String);
  return {
    positions, returns: settings.flush ? ['Rinse Port'] : ['Original', ...positions],
    minDepth: capability.minProbeDepthMm, maxDepth: capability.maxProbeDepthMm,
    minTime: capability.minDurationSeconds, maxTime: capability.maxDurationSeconds,
  };
}

export function samplerRawNumber(text: string, min?: number, max?: number): number | undefined {
  return text.length <= 64 && parseNumberDraft(text, { min, max, allowScientificNotation: true }).status === 'valid' ? Number(text) : undefined;
}

export function consistentAutoSamplerProjection(settings: AutoSampler | null | undefined,
  projection: unknown): projection is AutoSamplerDecimalText | undefined | null {
  if (!SAMPLER_VALUES.some(field => settings?.[field] != null)) return projection == null;
  if (!projection || typeof projection !== 'object' || Array.isArray(projection)) return false;
  const values = projection as Record<string, unknown>;
  if (Object.keys(values).some(key => !SAMPLER_VALUES.some(field => field === key))) return false;
  return SAMPLER_VALUES.every(field => {
    const alias = settings?.[field], text = values[field];
    return alias == null ? text == null : typeof text === 'string' && accessoryDefaultText(text) === text && Number(text) === alias;
  });
}

export function samplerTextForSettings(settings: AutoSampler | null | undefined,
  accepted?: AutoSamplerDecimalText | null): AutoSamplerDecimalText | undefined {
  const text: AutoSamplerDecimalText = {};
  for (const field of SAMPLER_VALUES) {
    const value = settings?.[field];
    if (value == null) continue;
    const previous = accepted?.[field];
    const exact = previous != null && Number(previous) === value ? previous : accessoryDefaultText(String(value));
    if (exact !== undefined) text[field] = exact;
  }
  return Object.keys(text).length ? text : undefined;
}

export function samplerWireNumbers(settings: AutoSampler | null | undefined, text?: AutoSamplerDecimalText | null) {
  if (!text || !consistentAutoSamplerProjection(settings, text)) return [];
  return SAMPLER_VALUES.flatMap(field => {
    const alias = settings?.[field], exact = text[field];
    return alias != null && exact != null && accessoryDefaultText(String(alias)) === undefined ? [[field, exact] as const] : [];
  });
}

export function samplerDraftIssues(settings: AutoSampler | null | undefined, raw: SamplerDraftInputs | undefined): MethodValidationIssue[] {
  if (!settings?.enabled || !raw) return [];
  return SAMPLER_VALUES.flatMap((field) => {
    const text = raw[field];
    if (text === undefined || accessoryDefaultText(text, 0, field === 'probeDepthMm' ? 152 : 9999) !== undefined) return [];
    return [{ field: `${AUTO_SAMPLER_PATH}.${field}`, severity: 'error', code: 'InvalidAutoSamplerNumber', message: i18n.t('methods:autoSampler.invalidNumber') }];
  });
}

export function samplerBounds(field: RowField, layout: SamplerLayout) {
  return field === 'probeDepthMmOverride' ? [layout.minDepth, layout.maxDepth] as const : [layout.minTime, layout.maxTime] as const;
}

export function samplerPasteValue(field: RowField, text: string, layout: SamplerLayout): string | undefined {
  const trimmed = text.trim();
  if (field === 'position') return layout.positions.includes(trimmed) ? trimmed : undefined;
  if (field === 'returnPosition') {
    if (!trimmed) return '';
    return layout.returns.find((name) => name.toLowerCase() === trimmed.toLowerCase());
  }
  if (inheritsTargetTemperature(trimmed)) return '';
  const [min,max] = samplerBounds(field, layout);
  return samplerRawNumber(trimmed, min, max) !== undefined ? trimmed : undefined;
}

export function sampleSamplerValue(row: SampleRow, field: RowField): string {
  const value = row.autoSampler?.[field];
  return value == null ? '' : String(value);
}

export function withSamplerRowValue(row: SampleRow, field: RowField, raw: string): RowSampler {
  const previous = row.autoSampler;
  if (field === 'position') return { ...previous, position: raw ? Number(raw) : null };
  const value = field === 'returnPosition' ? (raw || null) : (inheritsTargetTemperature(raw) ? null : raw);
  return { ...previous, [field]: value };
}

export function changeSamplerRows(
  template: SampleTemplate | null | undefined,
  layout: SamplerLayout | undefined,
  mode: 'layout' | 'added',
  previous?: SampleTemplate | null,
) {
  const replacements: { rowId: string; name: string; position?: [number, number]; returnPosition?: [string, string] }[] = [];
  if (!template || !layout?.positions.length) return { template, replacements };
  const existing = mode === 'added' ? new Set(previous?.rows.map((row) => row.id)) : undefined;
  const rows = template.rows.map((row, index) => {
    if (existing?.has(row.id)) return row;
    const sampler = row.autoSampler;
    const position = sampler?.position;
    const target = sampler?.returnPosition;
    const movePosition = position == null || (mode === 'layout' && !layout.positions.includes(String(position)));
    const moveReturn = mode === 'layout' && target != null && !layout.returns.includes(target);
    if (!movePosition && !moveReturn) return row;
    const next = movePosition ? Number(layout.positions[index % layout.positions.length]) : position;
    if ((movePosition && position != null) || moveReturn) replacements.push({
      rowId: row.id, name: row.sampleId,
      ...(next != null && movePosition && position != null ? { position: [position, next] as [number, number] } : {}),
      ...(target != null && moveReturn ? { returnPosition: [target, layout.returns[0]!] as [string, string] } : {}),
    });
    return { ...row, autoSampler: { ...sampler, position: next, ...(moveReturn ? { returnPosition: null } : {}) } };
  });
  return { template: rows.every((row, i) => row === template.rows[i]) ? template : { ...template, rows }, replacements };
}
