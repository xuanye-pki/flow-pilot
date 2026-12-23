import { describe, expect, it } from 'vitest';
import { defaultWavelengthQuantSettings, fieldsFromWavelengthQuant, parseWavelengthQuant,
  operandPath, analyticalIdPath, referencedWavelengthIds, type WavelengthQuantFields } from './wavelengthQuantDraft';
import type { WavelengthDraftRow } from './wavelengthProgram';

const a: WavelengthDraftRow = { id: 'a', input: '562.0000000000000000000000001' };
const b: WavelengthDraftRow = { id: 'b', input: '562.0000000000000000000000002' };
const c: WavelengthDraftRow = { id: 'c', input: '650' };
const sameNumeric = [a, b, c];

describe('Wavelength Quant operand drafts', () => {
  it('keeps a primary binding by row identity across reorder and edits, including binary-equal values', () => {
    const fields: WavelengthQuantFields = { analyticalWavelengthId: b.id, quant: null };
    expect(Number(a.input)).toBe(Number(b.input));
    expect(parseWavelengthQuant(fields, sameNumeric)).toEqual({ issues: [], analyticalWavelengthId: 'b', quant: null });
    expect(parseWavelengthQuant(fields, [c, { ...b, input: '563' }, a])).toEqual({
      issues: [], analyticalWavelengthId: 'b', quant: null,
    });
    expect(parseWavelengthQuant(fields, [a, c]).issues.map(issue => issue.field)).toEqual([analyticalIdPath]);
    expect(parseWavelengthQuant({ ...fields, analyticalWavelengthId: a.id }, [a, c]).issues).toEqual([]);
  });

  it('keeps legacy metadata sparse instead of inferring a signal from the first or closest row', () => {
    const old = { methodType: 'WavelengthQuant' as const, instrumentModel: 'Lambda 365+', schemaVersion: 1,
      wavelengths: sameNumeric.map(row => ({ id: row.id, wavelengthNm: Number(row.input) })), analyticalWavelengthId: c.id };
    expect(fieldsFromWavelengthQuant(old)).toEqual({ analyticalWavelengthId: c.id, quant: null });
    const dangling = fieldsFromWavelengthQuant({ ...old, analyticalWavelengthId: 'unlisted-id' });
    expect(dangling.analyticalWavelengthId).toBe('unlisted-id');
    expect(parseWavelengthQuant(dangling, sameNumeric).issues).toMatchObject([{ field: analyticalIdPath,
      message: 'Analytical wavelength must reference an existing discrete wavelength in this method. Select again.' }]);
    const blank = fieldsFromWavelengthQuant({ ...old, analyticalWavelengthId: '00000000-0000-0000-0000-000000000000' });
    expect(blank.analyticalWavelengthId).toBeNull();
    expect(parseWavelengthQuant(blank, sameNumeric).issues).toMatchObject([{ field: analyticalIdPath,
      message: 'Select an existing discrete wavelength as the analytical wavelength.' }]);
  });

  it('reports each active missing operand and each stale stored inactive operand separately', () => {
    const fields = { analyticalWavelengthId: a.id, quant: { ...defaultWavelengthQuantSettings, ordinateMode: 'PeakArea',
      baselineMode: 'TwoPoint', signalEndWavelengthId: b.id, basePoint1WavelengthId: c.id } };
    expect(parseWavelengthQuant(fields, sameNumeric).issues.map(issue => issue.field)).toEqual([operandPath('basePoint2WavelengthId')]);
    const complete = { ...fields, quant: { ...fields.quant, basePoint2WavelengthId: c.id } };
    expect(parseWavelengthQuant(complete, sameNumeric).issues).toEqual([]);
    expect(referencedWavelengthIds(complete)).toEqual(['a', 'b', 'c', 'c']);
    const inactive = { ...complete, quant: { ...complete.quant, ordinateMode: 'Wavelength', baselineMode: 'None' } };
    expect(parseWavelengthQuant(inactive, [a, c]).issues.map(issue => issue.field)).toEqual([operandPath('signalEndWavelengthId')]);
    const cleared = { ...inactive, quant: { ...inactive.quant, signalEndWavelengthId: null } };
    expect(parseWavelengthQuant(cleared, [a, c]).issues).toEqual([]);
  });
});
