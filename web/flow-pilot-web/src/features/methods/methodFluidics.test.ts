import { describe, expect, it } from 'vitest';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from './methodSampleTemplate';
import { planSamplePaste, samplePasteColumns } from './methodSamplePaste';
import {
  activeSipper, defaultSipper, defaultStirrer, sipperDraftIssues, type FluidicsCapability,
} from './methodFluidics';

const pump: FluidicsCapability = {
  sipperAvailable: true, sipperPumpSpeed: { minRpm: 0.01, maxRpm: 100 }, stirrerSpeeds: ['Stop', 'Low', 'Medium', 'High'],
};
const noPump: FluidicsCapability = { sipperAvailable: true, sipperPumpSpeed: null, stirrerSpeeds: [] };

describe('Sipper and magnetic stirrer reference editor choices', () => {
  it('defaults RPM only with a distinct reported capability; unknown settings do not emit sample columns', () => {
    expect(defaultSipper(noPump)).not.toHaveProperty('pumpSpeedRpm');
    expect(defaultSipper(pump)).toMatchObject({ enabled: false, pumpSpeedRpm: 100, flush: true, promptBeforeFlushing: false,
      fillSeconds: 2, purgeSeconds: 2, delaySeconds: 2 });
    expect(defaultStirrer).toEqual({ enabled: false, speed: 'High' });
    const active = { ...defaultSipper(noPump), enabled: true };
    expect(activeSipper(active, noPump)).toBe(active);
    expect(activeSipper(active, { sipperAvailable: false, sipperPumpSpeed: null, stirrerSpeeds: [] })).toBeUndefined();
    expect(activeSipper(active, null)).toBeUndefined();
  });

  it('rejects decimal tail outside supported raw boundary only while enabled', () => {
    const active = { ...defaultSipper(pump), enabled: true };
    expect(sipperDraftIssues(active, { pumpSpeedRpm: '0.009999999999999999999999999999999' })[0]?.field)
      .toBe('configuration.accessories.sipper.pumpSpeedRpm');
    expect(sipperDraftIssues(active, { fillSeconds: '9999.00000000000000000000001' })[0]?.field)
      .toBe('configuration.accessories.sipper.fillSeconds');
    expect(sipperDraftIssues(active, { pumpSpeedRpm: '0.0100000000000000000000', fillSeconds: '9.999e3' })).toEqual([]);
    expect(sipperDraftIssues({ ...active, enabled: false }, { pumpSpeedRpm: 'bad' })).toEqual([]);
  });

  it('preserves exact Sipper override lexemes and blocks inactive headers and invalid rows before editing names', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const anchor = { rowId: row.id, columnId: 'sampleId' };
    for (const header of ['sipperFill', 'sipper.fillSecondsOverride', '  SIPPER 延迟时间 (s) *']) {
      const hidden = planSamplePaste(template, header + '\n30', samplePasteColumns(template, false, true), anchor);
      expect(hidden.fatal).toContain('表头未知');
      expect(hidden.template).toBe(template);
    }
    const visible = samplePasteColumns(template, false, true, undefined, undefined, undefined, true);
    const bad = planSamplePaste(template, 'Sample ID,sipperDelay\nWould rename,9999.00000000000000000000001', visible, anchor);
    expect(bad.issues[0]?.columnId).toBe('sipper.delaySecondsOverride');
    expect(bad.template).toBe(template);
    const good = planSamplePaste(template, 'sipperFill,sipperPurge,sipperDelay\n0,1.23000000000000,Default', visible, anchor);
    expect(good.template.rows[0]).toMatchObject({ id: row.id, sampleId: row.sampleId, sipper: {
      fillSecondsOverride: '0', purgeSecondsOverride: '1.23000000000000',
    } });
    expect(good.template.rows[0]?.sipper?.delaySecondsOverride).toBeUndefined();
  });
});
