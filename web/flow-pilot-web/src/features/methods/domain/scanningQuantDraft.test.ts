import { describe, expect, it } from 'vitest';
import { defaultScanningQuant, estimateScanningQuantAcquisition, fieldsFromQuant, hasConsistentQuantProjection, parseScanningQuant,
  quantAfterSave, quantPaths, serializeScanningQuantDraft } from './scanningQuantDraft';

const range = { startWavelengthInput: '200', endWavelengthInput: '400', intervalInput: '1' };
const base = defaultScanningQuant('Lambda 365+');

describe('Scanning Quant drafts', () => {
  it('matches the pinned planning estimate and preserves the current target’s descending draft semantics', () => {
    expect(estimateScanningQuantAcquisition(range, '480')).toEqual({ start: '200', end: '400', points: 201n, seconds: 25 });
    const reverse = { ...range, startWavelengthInput: '400', endWavelengthInput: '200' };
    expect(estimateScanningQuantAcquisition(reverse, '480')).toEqual({ start: '400', end: '200', points: 201n, seconds: 25 });
    expect(estimateScanningQuantAcquisition({ ...range, intervalInput: '3' }, '480')?.points).toBe(67n);
  });

  it('does not count a rounded equal-looking endpoint or cap a historically valid exact input', () => {
    const start = '200.00000000000000000000000001';
    const interval = '0.0000000000000000000000000001';
    expect(Number(start)).toBe(200);
    const short = { startWavelengthInput: start, endWavelengthInput: '201', intervalInput: '1' };
    expect(estimateScanningQuantAcquisition(short, '480')?.points).toBe(1n);
    const exact = estimateScanningQuantAcquisition({ ...short, endWavelengthInput: '200', intervalInput: interval }, '480')!;
    expect(exact.points).toBe(101n);
    expect(exact.seconds).toBeGreaterThan(0);
    expect(estimateScanningQuantAcquisition({ ...range, intervalInput: interval }, '480')?.points).toBe(2000000000000000000000000000001n);
  });

  it.each([
    [{ startWavelengthInput: '200.' }, '480'], [{ endWavelengthInput: '200' }, '480'],
    [{ endWavelengthInput: '189' }, '480'], [{ intervalInput: '0' }, '480'], [{}, '-1'], [{}, '480.'],
  ])('pauses the plan for incomplete, out-of-range, or invalid acquisition values: %j %s', (fields, speed) => {
    expect(estimateScanningQuantAcquisition({ ...range, ...fields }, speed)).toBeNull();
  });

  it('preserves long signal and boundary values for either acquisition direction', () => {
    const raw = { ...fieldsFromQuant(base), signalStartNm: '255.0000000000000000000000001',
      signalEndNm: '400', basePoint1Nm: '200.00', speedInput: '257.125' };
    const saved = parseScanningQuant(base, range, raw);
    expect(saved.issues).toEqual([]);
    expect(saved.configuration).toMatchObject({ analyticalWavelengthNm: 255, acquisition: { speedNmPerMin: 257.125 },
      quant: { signalStartNm: raw.signalStartNm, signalEndNm: '400', basePoint1Nm: '200.00' } });
    expect(parseScanningQuant(base, { ...range, startWavelengthInput: '400', endWavelengthInput: '200' }, raw).issues).toEqual([]);
  });

  it('keeps invalid and partial input for individual issue focus until corrected', () => {
    const raw = { ...fieldsFromQuant(base), signalStartNm: '255.' };
    const shrink = parseScanningQuant(base, { ...range, startWavelengthInput: '270' }, raw);
    expect(shrink.configuration).toBeNull();
    expect(shrink.issues.map(i => i.field)).toEqual([quantPaths.signalStartNm, quantPaths.signalEndNm, quantPaths.basePoint1Nm]);
    expect(new Set(shrink.issues.map(i => i.message)).size).toBe(3);
    expect(raw.signalStartNm).toBe('255.');
    expect(parseScanningQuant(base, range, { ...raw, signalStartNm: '255' }).issues).toEqual([]);
  });

  it('preserves but rejects a component label containing a storage-invalid character', () => {
    const raw = { ...fieldsFromQuant(base), componentName: 'DNA\0label' };
    const invalid = parseScanningQuant(base, range, raw);
    expect(invalid.configuration).toBeNull();
    expect(invalid.issues).toEqual([{ severity: 'error', field: quantPaths.componentName, code: 'InvalidScanningQuantField',
      message: 'Analyte name cannot contain NUL characters.' }]);
    expect(raw.componentName).toBe('DNA\0label');
    const ordinary = parseScanningQuant(base, range, { ...raw, componentName: '  总 DNA · 样品  ' });
    expect(ordinary.configuration?.quant?.componentName).toBe('总 DNA · 样品');
  });

  it('ignores inactive invalid values for persistence, not for the editing session', () => {
    const raw = { ...fieldsFromQuant(base), ordinateMode: 'Wavelength', baselineMode: 'None', signalEndNm: '265.', basePoint1Nm: '230.' };
    const saved = parseScanningQuant(base, range, raw);
    expect(saved.configuration?.quant).toMatchObject({ signalEndNm: null, basePoint1Nm: null, basePoint2Nm: '320' });
    expect(quantAfterSave(fieldsFromQuant(saved.configuration!), raw)).toEqual(raw);
    expect(parseScanningQuant(base, range, { ...raw, baselineMode: 'OnePoint' }).issues.map(i => i.field)).toEqual([quantPaths.basePoint1Nm]);
  });

  it('serializes only verified extreme legacy numeric lexemes without escaping the request structure', () => {
    const maximum = '79228162514264337593543950335';
    const historic = { ...base, quant: undefined };
    const dd = parseScanningQuant(historic, { ...range, intervalInput: maximum }, { ...fieldsFromQuant(historic), speedInput: maximum });
    expect(dd.issues).toEqual([]);
    const body = { expectedDraftVersion: 1, name: 'A "quoted" name', configuration: dd.configuration!, scanningQuantDecimalText: dd.decimalText! };
    const json = serializeScanningQuantDraft(body);
    expect(json).toContain('"intervalNm":' + maximum + ',"speedNmPerMin":' + maximum);
    expect(JSON.parse(json)).toEqual(JSON.parse(JSON.stringify(body)));
    const foreign = { ...body, scanningQuantDecimalText: { ...body.scanningQuantDecimalText, speedNmPerMin: '1' } };
    expect(serializeScanningQuantDraft(foreign)).toBe(JSON.stringify(foreign));
  });

  it('rejects missing or inconsistent exact projections; sub-binary edits remain exact', () => {
    const historic = { ...base, quant: undefined, analyticalWavelengthNm: 260.15 };
    const text = { startWavelengthNm: '200.0000000000000000000000001', endWavelengthNm: '400.0000000000000000000000001',
      intervalNm: '1.0000000000000000000000001', speedNmPerMin: '480.0000000000000000000000001',
      analyticalWavelengthNm: '260.1500000000000000000000001' };
    expect(hasConsistentQuantProjection(historic, text)).toBe(true);
    expect(hasConsistentQuantProjection(historic, undefined)).toBe(false);
    expect(hasConsistentQuantProjection(historic, { ...text, speedNmPerMin: '0480' })).toBe(false);
    expect(hasConsistentQuantProjection(historic, { ...text, speedNmPerMin: '481' })).toBe(false);
    const { endWavelengthNm: _, ...missing } = text;
    expect(hasConsistentQuantProjection(historic, { ...missing, extra: '400' })).toBe(false);
    const inputs = { startWavelengthInput: text.startWavelengthNm, endWavelengthInput: text.endWavelengthNm, intervalInput: text.intervalNm };
    const raw = fieldsFromQuant(historic, text);
    expect(raw).toMatchObject({ signalStartNm: text.analyticalWavelengthNm, componentName: '', ordinateMode: 'Wavelength', baselineMode: 'None' });
    expect(parseScanningQuant(historic, inputs, raw).decimalText).toEqual(text);
    const edited = parseScanningQuant(historic, inputs, { ...raw, speedInput: '480.0000000000000000000000002' });
    expect(edited.configuration).toEqual(historic);
    expect(edited.decimalText).toEqual({ ...text, speedNmPerMin: '480.0000000000000000000000002' });
  });
});
