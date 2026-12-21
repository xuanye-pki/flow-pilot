import { compareNumberDrafts, parseNumberDraft, shiftDecimal } from '../../shared/ui/inputs/numberDraft';
import type { components } from '../../infrastructure/http/generated/schema';
import type { MethodValidationIssue } from './methodApi';
import { usesPreparedConcentration, type EffectiveSampleConcentrations, type SampleTemplate } from './methodSampleTemplate';

export type CalibrationSettings = components['schemas']['MethodCalibrationSettings'];
export type CalibrationStandard = components['schemas']['MethodCalibrationStandard'];
export type CalibrationPreview = components['schemas']['MethodCalibrationPreview'];
export type CalibrationFields = Omit<CalibrationSettings, 'recalDays' | 'standardLevel'> & { recalDaysInput: string; standardLevel: string };
type PreparedCalibrationModelEdits = components['schemas']['MethodPreparedCalibrationModelEdits'];

const prefix = 'configuration.calibration.';
export const calibrationField = (field: string) => prefix + field;
export const responseField = (id: string) => calibrationField(`standards.${id}.response`);
export const calibrationDetailFields = new Set(['factor', 'slope', 'intercept', 'standards', 'standardLevel']);
export const calibrationSection = (path: string) => path.startsWith(prefix)
  ? (calibrationDetailFields.has(path.slice(prefix.length).split('.')[0]!) ? 'calibration' : 'quant')
  : undefined;

export const defaultCalibration: CalibrationSettings = {
  type: 'MultiStandard', curveType: 'Linear', forceZero: false, factor: '50', slope: '1', intercept: '0',
  forceRecalibration: true, recalDays: 7, checkR2: true, r2Limit: '0.995',
  checkStandardTolerance: true, standardTolerance: '5', checkControlTolerance: true, controlTolerance: '10',
  allowExtrapolation: false, standardLevel: null, standards: [],
};

export function calibrationFields(settings = defaultCalibration): CalibrationFields {
  const { recalDays, standardLevel, ...rest } = settings;
  return { ...rest, recalDaysInput: String(recalDays), standardLevel: standardLevel ?? '' };
}

const maxCoefficient = '79228162514264337593543950335';
export function exactCalibrationNumber(raw: string): string | null {
  if (raw.length > 64 || parseNumberDraft(raw, { allowScientificNotation: true }).status !== 'valid') return null;
  const canonical = shiftDecimal(raw, 0);
  if (canonical === null) return null;
  const [whole, fraction = ''] = canonical.replace(/^-/, '').split('.');
  const digits = (whole + fraction).replace(/^0+/, '');
  return fraction.length > 28 || digits.length > 29 || (digits.length === 29 && digits > maxCoefficient) ? null : canonical;
}

export type CalibrationLimitInput = 'recalDaysInput' | 'r2Limit' | 'standardTolerance' | 'controlTolerance';

export function validCalibrationLimit(key: CalibrationLimitInput, raw: string): boolean {
  if (key === 'recalDaysInput') return parseNumberDraft(raw, { integer: true, min: 1, max: 365 }).status === 'valid';
  const exact = exactCalibrationNumber(raw);
  return exact !== null && Number(exact) > 0 && (key !== 'r2Limit' || (compareNumberDrafts(exact, '1') ?? 1) <= 0);
}

export function standardRows(template: SampleTemplate | null | undefined, fields: CalibrationFields, effective?: EffectiveSampleConcentrations) {
  const dissolved = usesPreparedConcentration(template);
  const entries = new Map(fields.standards.map(entry => [entry.rowId, entry]));
  return (template?.rows ?? []).filter(row => row.type === 'Standard').map(row => ({
    row, concentration: exactCalibrationNumber((dissolved ? effective?.[row.id] : row.concentration)?.trim() ?? ''),
    response: entries.get(row.id)?.response ?? '',
    excluded: entries.get(row.id)?.excluded ?? false,
  }));
}

export function standardLevels(rows: ReturnType<typeof standardRows>, fields: CalibrationFields) {
  const levels = [...new Set(rows.flatMap(({ excluded, concentration }) =>
    !excluded && concentration !== null && Number(concentration) > 0 ? [concentration] : []))];
  const wanted = exactCalibrationNumber(fields.standardLevel);
  return { levels, selected: wanted !== null && levels.includes(wanted) ? wanted : levels[0] ?? '' };
}

export function setStandard(fields: CalibrationFields, rowId: string, patch: Partial<Pick<CalibrationStandard, 'response' | 'excluded'>>,
  keepEmpty = false): CalibrationFields {
  const current = fields.standards.find(entry => entry.rowId === rowId) ?? { rowId, response: null, excluded: false };
  const updated = { ...current, ...patch };
  const standards = fields.standards.filter(entry => entry.rowId !== rowId);
  if (updated.response || updated.excluded || keepEmpty) standards.push(updated);
  return { ...fields, standards };
}

export function copyEditedCalibrationStandards(saved: CalibrationSettings, working: CalibrationFields): CalibrationSettings | null {
  const { standards: savedEntries, ...savedControls } = calibrationFields(saved);
  const { standards: editedEntries, ...editedControls } = working;
  const keys = Object.keys(savedControls) as (keyof typeof savedControls)[];
  if (keys.length !== Object.keys(editedControls).length || keys.some(key => savedControls[key] !== editedControls[key])) return null;

  const edited = new Map(editedEntries.map(entry => [entry.rowId, entry]));
  if (editedEntries.length !== savedEntries.length || edited.size !== savedEntries.length ||
      new Set(savedEntries.map(entry => entry.rowId)).size !== savedEntries.length) return null;
  const standards: CalibrationStandard[] = [];
  let changed = false;
  for (const original of savedEntries) {
    const next = edited.get(original.rowId);
    if (!next || typeof next.excluded !== 'boolean') return null;
    // The editor keeps an expressly cleared entry so omission cannot be mistaken for clearing.
    const response = next.response === '' ? null : next.response;
    const responseChanged = response !== original.response;
    if (responseChanged && response !== null && (typeof response !== 'string' || exactCalibrationNumber(response) === null)) return null;
    const differs = responseChanged || next.excluded !== original.excluded;
    changed ||= differs;
    standards.push(differs ? { ...original, response, excluded: next.excluded } : original);
  }
  return changed ? { ...saved, standards } : saved;
}

export function copyPreparedCalibrationModel(saved: CalibrationSettings, working: CalibrationFields):
    { settings: CalibrationSettings; edits?: PreparedCalibrationModelEdits } | null {
  const { standards: _, ...baseline } = calibrationFields(saved);
  const { standards: __, ...controls } = working;
  const allowed: Array<keyof typeof baseline> = saved.type === 'MultiStandard' ? ['curveType', 'forceZero']
    : saved.type === 'SingleStandard' ? ['standardLevel']
    : saved.type === 'Factor' ? ['factor']
    : saved.type === 'SlopeIntercept' ? ['slope', 'intercept'] : [];
  const changed = (key: keyof typeof baseline) => baseline[key] !== working[key];
  if (Object.keys(controls).length !== Object.keys(baseline).length ||
      (Object.keys(baseline) as Array<keyof typeof baseline>).some(key => changed(key) && !allowed.includes(key)))
    return null;
  const edits = {
    editCurveType: changed('curveType'), editForceZero: changed('forceZero'), editStandardLevel: changed('standardLevel'),
    editFactor: changed('factor'), editSlope: changed('slope'), editIntercept: changed('intercept'),
  };
  if (!Object.values(edits).some(Boolean)) return { settings: saved };
  if (edits.editCurveType && !['Linear', 'Quadratic', 'Cubic'].includes(working.curveType)) return null;
  const nonzero = (raw: string) => {
    const value = exactCalibrationNumber(raw);
    return value !== null && (compareNumberDrafts(value, '0') ?? 0) !== 0;
  };
  if ((edits.editFactor && !nonzero(working.factor)) ||
      (edits.editSlope && !nonzero(working.slope)) ||
      (edits.editIntercept && exactCalibrationNumber(working.intercept) === null)) return null;
  if (edits.editStandardLevel) {
    const level = exactCalibrationNumber(working.standardLevel);
    // The Server proves membership on the resulting template; never infer it from
    // an older projected level or silently replace this explicit selection.
    if (!level || compareNumberDrafts(level, '0') !== 1 || level === exactCalibrationNumber(baseline.standardLevel)) return null;
  }
  return { settings: { ...saved,
    ...(edits.editCurveType ? { curveType: working.curveType } : {}),
    ...(edits.editForceZero ? { forceZero: working.forceZero } : {}),
    ...(edits.editStandardLevel ? { standardLevel: working.standardLevel } : {}),
    ...(edits.editFactor ? { factor: working.factor } : {}),
    ...(edits.editSlope ? { slope: working.slope } : {}),
    ...(edits.editIntercept ? { intercept: working.intercept } : {}),
  }, edits };
}

export function parseCalibration(fields: CalibrationFields, template: SampleTemplate | null | undefined,
  saved = defaultCalibration, options?: { effective?: EffectiveSampleConcentrations; preview?: boolean; preserveSavedNullResponses?: boolean }):
    { settings: CalibrationSettings | null; issues: MethodValidationIssue[] } {
  const issues: MethodValidationIssue[] = [];
  const check = (key: string, valid: boolean, message: string) => {
    if (!valid) issues.push({ severity: 'error', field: calibrationField(key), code: 'InvalidMethodCalibration', message });
  };
  const { recalDaysInput, standardLevel, standards: workingStandards, ...parameters } = fields;
  const recalDays = Number(recalDaysInput);
  check('recalDays', validCalibrationLimit('recalDaysInput', recalDaysInput),
    '重校准周期须为 1–365 天。');
  check('type', ['MultiStandard', 'SingleStandard', 'Factor', 'SlopeIntercept'].includes(fields.type), '请选择校准类型。');
  check('curveType', ['Linear', 'Quadratic', 'Cubic'].includes(fields.curveType), '请选择曲线拟合类型。');
  check('r2Limit', validCalibrationLimit('r2Limit', fields.r2Limit), 'R² 阈值必须大于 0 且不超过 1。');
  check('standardTolerance', validCalibrationLimit('standardTolerance', fields.standardTolerance), '标准容差必须大于 0%。');
  check('controlTolerance', validCalibrationLimit('controlTolerance', fields.controlTolerance), '质控容差必须大于 0%。');

  // A partial inactive coefficient remains in the working copy, not in persisted settings.
  for (const [key, active, label] of [
    ['factor', fields.type === 'Factor', '因子必须为有效数值，启用时不能为 0。'],
    ['slope', fields.type === 'SlopeIntercept', '斜率必须为有效数值，启用时不能为 0。'],
    ['intercept', fields.type === 'SlopeIntercept', '请输入有效截距。'],
  ] as const) {
    const text = exactCalibrationNumber(fields[key]);
    if (active) check(key, text !== null && (key === 'intercept' || Number(text) !== 0), label);
    else if (text === null) parameters[key] = saved[key];
  }

  const prepared = usesPreparedConcentration(template);
  const preparedSinglePreview = prepared && fields.type === 'SingleStandard' && options?.preview;
  const rows = standardRows(template, fields, options?.effective);
  const { selected } = standardLevels(rows, fields);
  const standards: CalibrationStandard[] = [];
  const savedResponses = new Map(saved.standards.map(entry => [entry.rowId, entry]));
  const authoredNulls = options?.preserveSavedNullResponses && !options.preview ? new Set(workingStandards
    .filter(entry => entry.response === null && entry.excluded === false).map(entry => entry.rowId)) : undefined;
  for (const rowState of rows) {
    const { row, response, excluded } = rowState;
    const savedResponse = savedResponses.get(row.id);
    if (!response && !excluded) {
      // A blank input alone does not prove that a saved empty entry should be retained.
      if (savedResponse?.response === null && savedResponse.excluded === false && authoredNulls?.has(row.id))
        standards.push(savedResponse);
      continue;
    }
    const valid = !response || exactCalibrationNumber(response) !== null;
    const inactive = inactiveStandard(rowState, fields, selected, prepared);
    if (!inactive && !preparedSinglePreview)
      check(`standards.${row.id}.response`, valid, '请输入有效标准响应或留空。');
    // Read-only projection: the oracle must see missing, never an old response that can
    // manufacture a fit for an incomplete selected level. The working text is untouched.
    const persisted = valid ? response || null : preparedSinglePreview && !excluded ? null : savedResponse?.response ?? null;
    if (persisted !== null || excluded) standards.push({ rowId: row.id, response: persisted, excluded });
  }
  const selectedInput = exactCalibrationNumber(standardLevel);
  // The Server selects the prepared level from actual weight/volume; never rewrite
  // the authored selection to a fallback inferred from dormant manual concentrations.
  const currentLevel = fields.type === 'SingleStandard' && !prepared
    ? (selectedInput === selected ? standardLevel : selected || null)
    : (selectedInput !== null && Number(selectedInput) > 0 ? standardLevel : null);
  return { settings: issues.length ? null : { ...parameters, recalDays, standardLevel: currentLevel, standards }, issues };
}

function inactiveStandard(row: ReturnType<typeof standardRows>[number], fields: CalibrationFields, selected: string, prepared: boolean) {
  return row.excluded || (fields.type === 'SingleStandard' && Boolean(selected) && row.concentration !== selected &&
    (!prepared || (row.concentration !== null && Number(row.concentration) > 0)));
}

function inactiveIncompleteStandards(working: CalibrationFields, template: SampleTemplate | null | undefined, effective?: EffectiveSampleConcentrations) {
  const prepared = usesPreparedConcentration(template);
  const rows = standardRows(template, working, effective);
  const { selected } = standardLevels(rows, working);
  return rows.filter(row => row.response && exactCalibrationNumber(row.response) === null &&
    inactiveStandard(row, working, selected, prepared));
}

// The same owned oracle is needed to classify partial responses outside the chart pane.
export function needsPreparedResponseProjection(working: CalibrationFields | null | undefined,
  template: SampleTemplate | null | undefined) {
  return working?.type === 'SingleStandard' && usesPreparedConcentration(template) &&
    standardRows(template, working).some(({ response, excluded }) => !!response && !excluded && exactCalibrationNumber(response) === null);
}

export function preparedInactiveResponsePaths(working: CalibrationFields, template: SampleTemplate | null | undefined,
  effective: EffectiveSampleConcentrations): string[] {
  return working.type === 'SingleStandard' && usesPreparedConcentration(template)
    ? inactiveIncompleteStandards(working, template, effective).map(({ row }) => responseField(row.id)) : [];
}

export function preserveInactiveCalibration(saved: CalibrationFields, working: CalibrationFields,
  template: SampleTemplate | null | undefined, effective?: EffectiveSampleConcentrations): CalibrationFields {
  let preserved = saved;
  for (const row of inactiveIncompleteStandards(working, template, effective))
    preserved = setStandard(preserved, row.row.id, { response: row.response });
  return {
    ...preserved,
    ...(saved.type !== 'Factor' && exactCalibrationNumber(working.factor) === null ? { factor: working.factor } : {}),
    ...(saved.type !== 'SlopeIntercept' && exactCalibrationNumber(working.slope) === null ? { slope: working.slope } : {}),
    ...(saved.type !== 'SlopeIntercept' && exactCalibrationNumber(working.intercept) === null ? { intercept: working.intercept } : {}),
  };
}
