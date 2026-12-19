import { describe, expect, it } from 'vitest';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from './methodSampleTemplate';
import { assignSampleCells, defaultCellChanger } from './methodAccessories';
import {
  changePeltier, changeTemperatureHolder, defaultPeltier, routineTarget, temperatureDraftIssues, type TemperatureCapability,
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
