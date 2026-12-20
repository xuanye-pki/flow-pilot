import { describe, expect, it } from 'vitest';
import {
  calibrationFields, calibrationSection, exactCalibrationNumber, parseCalibration,
  preserveInactiveCalibration, responseField, setStandard, standardLevels, standardRows,
} from './calibrationDraft';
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

  it('keeps rows tied to UUID through reorder, removes orphaned response writes, and leaves original input untouched', () => {
    const original = calibrationFields();
    const draft = setStandard(setStandard(original, x.id, { response: '4' }), y.id, { response: '-2' });
    const reordered = parseCalibration(draft, { ...template, rows: [y, x, other] }).settings?.standards;
    expect(reordered?.map(value => [value.rowId, value.response])).toEqual([[y.id, '-2'], [x.id, '4']]);
    const removed = parseCalibration(draft, { ...template, rows: [y, other] }).settings?.standards;
    expect(removed?.map(value => value.rowId)).toEqual([y.id]);
    expect(original.standards).toEqual([]);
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
