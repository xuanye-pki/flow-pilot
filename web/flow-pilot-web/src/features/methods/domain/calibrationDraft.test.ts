import { describe, expect, it } from 'vitest';
import {
  calibrationFields, calibrationSection, copyEditedCalibrationStandards, copyPreparedCalibrationModel, defaultCalibration, exactCalibrationNumber, parseCalibration,
  preserveInactiveCalibration, responseField, setStandard, standardLevels, standardRows,
} from './calibrationDraft';

describe('prepared calibration model copy intent', () => {
  it.each([
    ['MultiStandard', { curveType: 'Quadratic', forceZero: true }, { editCurveType: true, editForceZero: true }],
    ['SingleStandard', { standardLevel: '01.00000' }, { editStandardLevel: true }],
    ['Factor', { factor: '1.000000000000000000002' }, { editFactor: true }],
    ['SlopeIntercept', { slope: '+01.7500', intercept: '-00.12500' }, { editSlope: true, editIntercept: true }],
  ] as const)('maps only active %s controls and preserves raw input and ordered calibration rows', (type, changed, expected) => {
    const baseline = { ...defaultCalibration, type, factor: '1.000000000000000000001', standardLevel: '0.50000',
      standards: [{ rowId: 'missing', response: null, excluded: false }, { rowId: 'first', response: '001.2500', excluded: false }] };
    const fields = calibrationFields(baseline);
    const copy = copyPreparedCalibrationModel(baseline, { ...fields, ...changed });
    expect(copy).toMatchObject({ settings: { ...baseline, ...changed }, edits: expected });
    expect(copy?.settings.standards).toBe(baseline.standards);
    expect(copyPreparedCalibrationModel(baseline, fields)).toEqual({ settings: baseline });
    expect(copyPreparedCalibrationModel(baseline, { ...fields, checkControlTolerance: !fields.checkControlTolerance })).toBeNull();
    expect(copyPreparedCalibrationModel(baseline, { ...fields, type: type === 'Factor' ? 'MultiStandard' : 'Factor' })).toBeNull();
  });

  it('refuses zero/invalid active inputs, a duplicate Single level value, and dormant coefficient changes', () => {
    const factor = { ...defaultCalibration, type: 'Factor' };
    const slope = { ...defaultCalibration, type: 'SlopeIntercept' };
    const single = { ...defaultCalibration, type: 'SingleStandard', standardLevel: '1.00' };
    expect(copyPreparedCalibrationModel(factor, { ...calibrationFields(factor), factor: '-0.000' })).toBeNull();
    expect(copyPreparedCalibrationModel(slope, { ...calibrationFields(slope), intercept: '2e' })).toBeNull();
    expect(copyPreparedCalibrationModel(single, { ...calibrationFields(single), standardLevel: '001.0000' })).toBeNull();
    expect(copyPreparedCalibrationModel(single, { ...calibrationFields(single), standardLevel: '-2' })).toBeNull();
    expect(copyPreparedCalibrationModel(single, { ...calibrationFields(single), intercept: '-3' })).toBeNull();
  });
});
import type { SampleRow, SampleTemplate } from './methodSampleTemplate';

const standard = (id: string, concentration: string, type = 'Standard'): SampleRow =>
  ({ id, concentration, type, sampleId: id, groupId: null, description: null, comments: null, factor: null, values: {} });
const x = standard('a', '2.00');
const y = standard('b', '2');
const other = standard('c', '1');
const template: SampleTemplate = { rows: [x, y, other, standard('d', '1', 'Control')], columns: [] };

describe('scanning quant calibration working copies', () => {
  it('keeps exact decimal strings while grouping normalized repeated levels and selecting only positive standards', () => {
    const first = setStandard({ ...calibrationFields(), type: 'SingleStandard', standardLevel: '2.00' }, x.id, {
      response: '4.000000000000000000000000001',
    });
    expect(standardLevels(standardRows(template, first), first)).toEqual({ levels: ['2', '1'], selected: '2' });
    expect(parseCalibration(first, template)).toMatchObject({ issues: [], settings: {
      standardLevel: '2.00', standards: [{ rowId: x.id, response: '4.000000000000000000000000001', excluded: false }],
    } });
    expect(standardLevels(standardRows(template, { ...first, standardLevel: '9' }), { ...first, standardLevel: '9' }).selected).toBe('2');
  });

  it.each(['DissolvedSolid', 'DissolvedAndDilution'])('never uses manual concentrations or a guessed selection for %s', preparationMode => {
    const prepared = { ...template, preparationMode };
    const fields = { ...calibrationFields(), type: 'SingleStandard', standardLevel: '8.000' };
    expect(standardLevels(standardRows(prepared, fields), fields)).toEqual({ levels: [], selected: '' });
    expect(standardRows(prepared, fields, { a: '2.5', c: '3' }).map(row => row.concentration)).toEqual(['2.5', null, '3']);
    expect(standardLevels(standardRows(prepared, fields, { a: '2.5', c: '3' }), fields)).toEqual({
      levels: ['2.5', '3'], selected: '2.5',
    });
    expect(parseCalibration(fields, prepared).settings?.standardLevel).toBe('8.000');
    expect(parseCalibration(fields, { ...prepared, preparationMode: 'Concentration' }).settings?.standardLevel).toBe('2');
  });

  it('copies only existing responses by stable ID and keeps authored order, raw precision and explicit nulls', () => {
    const saved = { ...defaultCalibration, standardLevel: '9.0000', standards: [
      { rowId: 'b', response: '4.0000', excluded: false },
      { rowId: 'c', response: null, excluded: false },
      { rowId: 'a', response: null, excluded: false },
    ] };
    const original = calibrationFields(saved);
    const markedClear = setStandard(original, 'b', { response: '' }, true);
    const edited = setStandard(markedClear, 'a', { response: '+2.0000000000000000000000010', excluded: true });
    expect(copyEditedCalibrationStandards(saved, edited)?.standards).toEqual([
      { rowId: 'b', response: null, excluded: false },
      { rowId: 'c', response: null, excluded: false },
      { rowId: 'a', response: '+2.0000000000000000000000010', excluded: true },
    ]);
    expect(copyEditedCalibrationStandards(saved, edited)?.standards[1]).toBe(saved.standards[1]);
    expect(copyEditedCalibrationStandards(saved, original)).toBe(saved);
    expect(saved.standards[0]?.response).toBe('4.0000');

    expect(copyEditedCalibrationStandards(saved, setStandard(original, 'b', { response: '' }))).toBeNull();
    expect(copyEditedCalibrationStandards(saved, setStandard(markedClear, 'a', { response: '2e' }))).toBeNull();
    expect(copyEditedCalibrationStandards(saved, setStandard(markedClear, 'new', { response: '4' }))).toBeNull();
    expect(copyEditedCalibrationStandards(saved, { ...edited, standards: [edited.standards[0]!, edited.standards[0]!, edited.standards[2]!] })).toBeNull();
    expect(copyEditedCalibrationStandards(saved, { ...edited, standardLevel: '9' })).toBeNull();
  });

  it('keeps rows tied to UUID through reorder, removes orphaned response writes, and leaves original input untouched', () => {
    const original = calibrationFields();
    const draft = setStandard(setStandard(original, x.id, { response: '4' }), y.id, { response: '-2' });
    const reordered = parseCalibration(draft, { ...template, rows: [y, x, other] }).settings?.standards;
    expect(reordered?.map(value => [value.rowId, value.response])).toEqual([[y.id, '-2'], [x.id, '4']]);
    const removed = parseCalibration(draft, { ...template, rows: [y, other] }).settings?.standards;
    expect(removed?.map(value => value.rowId)).toEqual([y.id]);
    expect(original.standards).toEqual([]);
  });

  it('keeps only an already saved and still authored literal-null response on ordinary Save, not on preview', () => {
    const standards = [
      { rowId: x.id, response: null, excluded: false },
      { rowId: y.id, response: '004.25000', excluded: false },
      { rowId: other.id, response: '002.50000', excluded: false },
      { rowId: 'removed', response: null, excluded: false },
      { rowId: 'retyped', response: null, excluded: false },
      { rowId: 'no longer authored', response: null, excluded: false },
      { rowId: 'was excluded', response: null, excluded: true },
    ];
    const saved = { ...defaultCalibration, standards };
    const work = calibrationFields(saved);
    const edited = setStandard({ ...work, standards: [...work.standards.filter(entry => entry.rowId !== 'no longer authored'),
      { rowId: 'new empty', response: null, excluded: false }] }, y.id, { response: '' }, true);
    const latest = setStandard(edited, 'was excluded', { excluded: false }, true);
    const manual: SampleTemplate = { ...template, preparationMode: 'Concentration', rows: [...template.rows,
      standard('retyped', '1', 'Control'), standard('no longer authored', '1'), standard('was excluded', '1'),
      standard('new empty', '1'), standard('never entered', '1')] };
    const result = parseCalibration(latest, manual, saved, { preserveSavedNullResponses: true });
    expect(result.issues).toEqual([]);
    expect(result.settings?.standards).toEqual([standards[0], standards[2]]);
    expect(result.settings?.standards[0]).toBe(standards[0]);
    expect(parseCalibration(latest, manual, saved, { preview: true, preserveSavedNullResponses: true }).settings?.standards)
      .toEqual([standards[2]]);
    expect(parseCalibration(latest, manual, saved).settings?.standards).toEqual([standards[2]]);
    expect(standards[1]?.response).toBe('004.25000');
  });

  it('blocks active invalid input, preserves it when inactive without replacing previously saved values', () => {
    const defaults = calibrationFields();
    const original = setStandard(defaults, x.id, { response: '2' });
    const saved = parseCalibration(original, template).settings!;
    const invalidResponse = setStandard(original, x.id, { response: '4.' });
    expect(parseCalibration(invalidResponse, template, saved)).toMatchObject({
      settings: null, issues: [{ field: responseField(x.id) }],
    });
    expect(calibrationSection(responseField(x.id))).toBe('calibration');
    const hidden = setStandard(invalidResponse, x.id, { excluded: true });
    const settings = parseCalibration(hidden, template, saved).settings!;
    expect(settings.standards).toEqual([{ rowId: x.id, excluded: true, response: '2' }]);
    expect(preserveInactiveCalibration(calibrationFields(settings), hidden, template).standards[0]?.response).toBe('4.');
    const activeFactor = { ...defaults, type: 'Factor', factor: '0' };
    expect(parseCalibration(activeFactor, template).issues.map(issue => issue.field)).toEqual(['configuration.calibration.factor']);
    const partSlope = { ...defaults, type: 'Factor', slope: '.-' };
    expect(parseCalibration(partSlope, template).settings?.slope).toBe('1');
    expect(preserveInactiveCalibration(defaults, partSlope, template).slope).toBe('.-');
  });

  it.each([true, false])('enforces exact limits and blocks invalid values when checks are %s', enabled => {
    const settings = { ...calibrationFields(), r2Limit: '1.000000000000000000000000001',
      recalDaysInput: '366', standardTolerance: '-0.1', controlTolerance: '0',
      forceRecalibration: enabled, checkR2: enabled, checkStandardTolerance: enabled, checkControlTolerance: enabled };
    const parsed = parseCalibration(settings, template);
    expect(parsed.settings).toBeNull();
    expect(parsed.issues.map(issue => issue.field)).toEqual([
      'configuration.calibration.recalDays', 'configuration.calibration.r2Limit',
      'configuration.calibration.standardTolerance', 'configuration.calibration.controlTolerance',
    ]);
    expect(exactCalibrationNumber('1e-29')).toBeNull();
    expect(exactCalibrationNumber('4\0')).toBeNull();
    expect(exactCalibrationNumber('-.4e-20')).toBe('-0.000000000000000000004');
    expect(exactCalibrationNumber('79228162514264337593543950335')).toBe('79228162514264337593543950335');
  });
});
