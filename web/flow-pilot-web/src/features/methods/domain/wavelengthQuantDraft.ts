import { i18n } from '../../../shared/i18n';
import { compareNumberDrafts } from '../../../shared/ui/inputs/numberDraft';
import type { CreateMethodPayload, MethodValidationIssue } from '../api/methodApi';
import { defaultWavelengthProgramRows, normalizeWavelengthDecimal, type WavelengthDraftRow } from './wavelengthProgram';
import { quantUnits } from './scanningQuantDraft';

export type WavelengthQuantConfiguration = Extract<CreateMethodPayload['configuration'], { methodType: 'WavelengthQuant' }>;
export type WavelengthQuantSettings = NonNullable<WavelengthQuantConfiguration['quant']>;
export type WavelengthQuantFields = {
  analyticalWavelengthId: string | null;
  quant: WavelengthQuantSettings | null;
};

const emptyUuid = '00000000-0000-0000-0000-000000000000';
export const analyticalIdPath = 'configuration.analyticalWavelengthId';
export const operandPath = (key: keyof WavelengthQuantSettings) => `configuration.quant.${key}`;
export const defaultWavelengthQuantSettings: WavelengthQuantSettings = {
  componentName: 'dsDNA', concentrationUnit: 'ng/µL', ordinateMode: 'Wavelength', baselineMode: 'None',
  signalEndWavelengthId: null, basePoint1WavelengthId: null, basePoint2WavelengthId: null,
};

export function defaultWavelengthQuant(model: string): WavelengthQuantConfiguration {
  return { methodType: 'WavelengthQuant', schemaVersion: 1, instrumentModel: model,
    wavelengths: defaultWavelengthProgramRows(), analyticalWavelengthId: emptyUuid };
}

export function fieldsFromWavelengthQuant(config: WavelengthQuantConfiguration): WavelengthQuantFields {
  return { analyticalWavelengthId: config.analyticalWavelengthId === emptyUuid ? null : config.analyticalWavelengthId,
    quant: config.quant ?? null };
}

export const peakOrdinate = (value?: string) => value === 'PeakHeight' || value === 'PeakArea';
export const firstBaseline = (value?: string) => value === 'OnePoint' || value === 'TwoPoint';
export const referencedWavelengthIds = (fields: WavelengthQuantFields) => [
  fields.analyticalWavelengthId, fields.quant?.signalEndWavelengthId, fields.quant?.basePoint1WavelengthId, fields.quant?.basePoint2WavelengthId,
].flatMap(id => id ? [id] : []);

export function parseWavelengthQuant(fields: WavelengthQuantFields, rows: readonly WavelengthDraftRow[]) {
  const issues: MethodValidationIssue[] = [];
  const check = (valid: boolean, field: string, message: string) => {
    if (!valid) issues.push({ severity: 'error', field, code: 'InvalidWavelengthQuantField', message });
  };
  const lookup = new Map(rows.map(row => [row.id, normalizeWavelengthDecimal(row.input)]));
  const bind = (id: string | null | undefined, field: string, label: string, required: boolean) => {
    if (id == null && !required) return;
    const exact = id ? lookup.get(id) : undefined;
    check(exact !== undefined, field, field === analyticalIdPath && id == null
      ? i18n.t('methods:wavelengthQuant.draft.selectAnalytical')
      : i18n.t('methods:wavelengthQuant.draft.mustReference', { label }));
    return exact;
  };
  const start = bind(fields.analyticalWavelengthId, analyticalIdPath, i18n.t('methods:wavelengthQuant.draft.analyticalLabel'), true);
  if (fields.quant) {
    const q = fields.quant;
    const name = q.componentName.trim();
    check(!name.includes('\0') && name.length > 0 && name.length <= 200, operandPath('componentName'),
      i18n.t(name.includes('\0') ? 'methods:wavelengthQuant.draft.componentNullChar' : 'methods:wavelengthQuant.draft.componentLength'));
    check(quantUnits.some(unit => unit === q.concentrationUnit), operandPath('concentrationUnit'), i18n.t('methods:wavelengthQuant.draft.selectUnit'));
    check(['Wavelength', 'PeakHeight', 'PeakArea'].includes(q.ordinateMode), operandPath('ordinateMode'), i18n.t('methods:wavelengthQuant.draft.selectOrdinate'));
    check(['None', 'OnePoint', 'TwoPoint'].includes(q.baselineMode), operandPath('baselineMode'), i18n.t('methods:wavelengthQuant.draft.selectBaseline'));
    const peak = peakOrdinate(q.ordinateMode);
    const end = bind(q.signalEndWavelengthId, operandPath('signalEndWavelengthId'), i18n.t('methods:wavelengthQuant.draft.signalEndLabel'), peak);
    if (peak && start && end) check((compareNumberDrafts(start, end) ?? 0) < 0,
      operandPath('signalEndWavelengthId'), i18n.t('methods:wavelengthQuant.draft.peakEndOrder'));
    bind(q.basePoint1WavelengthId, operandPath('basePoint1WavelengthId'), i18n.t('methods:wavelengthQuant.draft.basePoint1Label'), firstBaseline(q.baselineMode));
    bind(q.basePoint2WavelengthId, operandPath('basePoint2WavelengthId'), i18n.t('methods:wavelengthQuant.draft.basePoint2Label'), q.baselineMode === 'TwoPoint');
  }
  return { issues, analyticalWavelengthId: fields.analyticalWavelengthId,
    quant: fields.quant && { ...fields.quant, componentName: fields.quant.componentName.trim() } };
}
