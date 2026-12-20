import { compareNumberDrafts } from '../../shared/ui/inputs/numberDraft';
import type { CreateMethodPayload, MethodValidationIssue } from './methodApi';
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
      ? '请选择已有的离散波长作为定量波长。'
      : `${label}必须引用当前方法中已有的离散波长点，请重新选择。`);
    return exact;
  };
  const start = bind(fields.analyticalWavelengthId, analyticalIdPath, '定量波长', true);
  if (fields.quant) {
    const q = fields.quant;
    const name = q.componentName.trim();
    check(!name.includes('\0') && name.length > 0 && name.length <= 200, operandPath('componentName'),
      name.includes('\0') ? '分析物名称不能包含空字符。' : '请输入 1–200 字的分析物名称。');
    check(quantUnits.some(unit => unit === q.concentrationUnit), operandPath('concentrationUnit'), '请选择浓度单位。');
    check(['Wavelength', 'PeakHeight', 'PeakArea'].includes(q.ordinateMode), operandPath('ordinateMode'), '请选择有效信号类型。');
    check(['None', 'OnePoint', 'TwoPoint'].includes(q.baselineMode), operandPath('baselineMode'), '请选择有效基线模式。');
    const peak = peakOrdinate(q.ordinateMode);
    const end = bind(q.signalEndWavelengthId, operandPath('signalEndWavelengthId'), '信号结束波长', peak);
    if (peak && start && end) check((compareNumberDrafts(start, end) ?? 0) < 0,
      operandPath('signalEndWavelengthId'), '峰信号的结束波长必须大于起始波长。');
    bind(q.basePoint1WavelengthId, operandPath('basePoint1WavelengthId'), '基线点 1', firstBaseline(q.baselineMode));
    bind(q.basePoint2WavelengthId, operandPath('basePoint2WavelengthId'), '基线点 2', q.baselineMode === 'TwoPoint');
  }
  return { issues, analyticalWavelengthId: fields.analyticalWavelengthId,
    quant: fields.quant && { ...fields.quant, componentName: fields.quant.componentName.trim() } };
}
