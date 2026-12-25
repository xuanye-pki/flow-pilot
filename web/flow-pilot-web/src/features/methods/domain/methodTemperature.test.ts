import { describe, expect, it } from 'vitest';
import { defaultScanningQuant, serializeScanningQuantDraft } from './scanningQuantDraft';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from './methodSampleTemplate';
import { assignSampleCells, defaultCellChanger } from './methodAccessories';
import {
  changePeltier, changeTemperatureHolder, consistentPeltierProjection, defaultPeltier, peltierProjectionInputs, peltierTextForSettings,
  routineTarget, temperatureDraftIssues, type PeltierDecimalText, type TemperatureCapability,
} from './methodTemperature';

const capability: TemperatureCapability = { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] };
const base = [5, 8];
describe('reference temperature configuration', () => {
  it('couples PTCK, holder and physical remap without replacing row identity, zero or Autozero state', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const template = { ...first.template, rows: [{ ...first.row, cell: 8, targetTemperatureCOverride: '0' }] };
    const previous = { linearCellChanger: { ...defaultCellChanger(base), autozeroEveryCell: false, autozeroCell: 8 } };
    const enabled = changePeltier(previous, { ...defaultPeltier('PTCK'), enabled: true }, capability, base);
    expect(enabled.linearCellChanger).toMatchObject({ enabled: true, slotCount: 1, enabledSlots: [1], autozeroEveryCell: false, autozeroCell: 1 });
    const assigned = assignSampleCells(template, enabled.linearCellChanger, 'remap');
    expect(assigned?.rows[0]).toMatchObject({ id: first.row.id, cell: 1, targetTemperatureCOverride: '0' });
    const off = changeTemperatureHolder(enabled, { ...enabled.linearCellChanger!, enabled: false }, base);
    expect(off.peltier?.enabled).toBe(false);
    expect(off.linearCellChanger).toMatchObject({ enabled: false, slotCount: 8 });
    expect(template.rows[0]?.cell).toBe(8);
  });

  it('enforces typed nested branches and reserves scoped CLR-bound serialization for existing numeric leaves', () => {
    const min = '-79228162514264337593543950335', max = '79228162514264337593543950335';
    const peltier = { enabled: false, kind: 'PTCK', targetTemperatureC: Number(min),
      ptck: { errorRangeC: 0, correction: { rateCPerMin: Number(max), waitMinutes: Number(min), holdMinutes: 0 } } };
    const exact: PeltierDecimalText = { targetTemperatureC: min,
      ptck: { errorRangeC: '0', correction: { rateCPerMin: max, waitMinutes: min, holdMinutes: '0' } } };
    expect(consistentPeltierProjection(peltier, exact)).toBe(true);
    expect(peltierTextForSettings(peltier, peltierProjectionInputs(exact))).toEqual(exact);
    for (const bad of [undefined, {}, { ...exact, ptck: {} }, { ...exact, ptck: { ...exact.ptck, correction: { rateCPerMin: max } } },
      { ...exact, ptck: { ...exact.ptck, forbidden: '0' } }, { ...exact, targetTemperatureC: '-1' },
      { ...exact, ptck: { ...exact.ptck, correction: { ...exact.ptck?.correction, startC: '0' } } }])
      expect(consistentPeltierProjection(peltier, bad)).toBe(false);
    expect(consistentPeltierProjection({ enabled: false, kind: 'PTCK', ptck: { correction: {} } }, undefined)).toBe(true);
    expect(consistentPeltierProjection({ enabled: false, kind: 'Routine', targetTemperatureC: 0 }, { targetTemperatureC: '0', ptck: {} })).toBe(false);

    const configuration = defaultScanningQuant('Lambda 365+');
    configuration.acquisition.speedNmPerMin = Number(max);
    configuration.accessories = { peltier, sipper: { enabled: false, pumpSpeedRpm: Number(max) },
      legacyAutoSampler: { enabled: false, probeDepthMm: Number(min) } };
    const command = { configuration, name: 'Offline numeric boundaries', peltierDecimalText: exact,
      autoSamplerDecimalText: { probeDepthMm: min }, sipperDecimalText: { pumpSpeedRpm: max },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: max, analyticalWavelengthNm: '255' },
    };
    const wire = serializeScanningQuantDraft(command);
    expect(JSON.parse(wire)).toEqual(command);
    for (const [name, value] of [['targetTemperatureC', min], ['rateCPerMin', max], ['waitMinutes', min],
      ['probeDepthMm', min], ['pumpSpeedRpm', max], ['speedNmPerMin', max]])
      expect(wire).toContain('"' + name + '":' + value);
    expect(wire).not.toContain('e+28');
  });

  it('validates incomplete raw input only when the relevant temperature control is active', () => {
    const routine = { ...defaultPeltier('Routine'), enabled: true, targetTemperatureC: 0 };
    expect(routineTarget(routine)).toBe(0);
    expect(temperatureDraftIssues(routine, { targetTemperatureC: '37.' })).toHaveLength(1);
    const dormant = { ...routine, routine: { temperatureControl: false, externalProbe: true } };
    expect(routineTarget(dormant)).toBeUndefined();
    expect(temperatureDraftIssues(dormant, { targetTemperatureC: '37.' })).toEqual([]);
    const predicted = { ...defaultPeltier('PTCK'), enabled: true };
    expect(temperatureDraftIssues(predicted, { 'ptck.correction.startC': 'bad' })).toEqual([]);
  });
});
