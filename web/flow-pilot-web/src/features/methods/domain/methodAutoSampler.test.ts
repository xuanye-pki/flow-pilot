import { consistentAutoSamplerProjection, samplerTextForSettings } from './methodAutoSampler';
import { defaultScanningQuant, serializeScanningQuantDraft } from './scanningQuantDraft';
import { describe, expect, it } from 'vitest';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from './methodSampleTemplate';
import { planSamplePaste, samplePasteColumns } from './methodSamplePaste';
import {
  changeSamplerRows, changeSamplerTray, defaultAutoSampler, samplerDraftIssues, samplerLayout,
  type AutoSamplerCapability,
} from './methodAutoSampler';

const capability: AutoSamplerCapability = {
  models: [{ model: 'S23', trayPositions: [21, 60, 90, 96] }, { model: 'S25', trayPositions: [21, 60, 90] }],
  minProbeDepthMm: 0, maxProbeDepthMm: 152, minDurationSeconds: 0, maxDurationSeconds: 9999,
};
const active = { ...defaultAutoSampler(), enabled: true, flush: false, trayPositions: 96 };
const first = () => addSampleRow(EMPTY_SAMPLE_TEMPLATE);

describe('legacy autosampler method configuration', () => {
  it('only projects known layouts, keeps Autozero out of sample and return choices', () => {
    expect(samplerLayout(defaultAutoSampler(), capability)).toBeUndefined();
    expect(samplerLayout({ ...active, model: 'S10' }, capability)).toBeUndefined();
    expect(samplerLayout({ ...active, model: 'S25' }, capability)).toBeUndefined();
    expect(samplerLayout(active, null)).toBeUndefined();
    const layout = samplerLayout({ ...active, autozeroPosition: 37 }, capability)!;
    expect(layout.positions).toHaveLength(95);
    expect(layout.positions).not.toContain('37');
    expect(layout.returns).toEqual(['Original', ...layout.positions]);
    expect(samplerLayout({ ...active, flush: true }, capability)?.returns).toEqual(['Rinse Port']);
  });

  it('derives one reviewable layout + mapping without changing compatible rows or prior history', () => {
    const { template, row } = first();
    const second = addSampleRow(template);
    const before = { ...second.template, rows: [
      { ...row, autoSampler: { position: 96, returnPosition: '95', probeDepthMmOverride: '0' } },
      { ...second.row, autoSampler: { position: 12, returnPosition: '13' } },
    ] };
    const next = changeSamplerTray(active, { model: 'S25' }, capability);
    expect(next).toMatchObject({ trayPositions: 21, autozeroPosition: 1 });
    const plan = changeSamplerRows(before, samplerLayout(next, capability), 'layout');
    expect(plan.replacements).toEqual([{ rowId: row.id, name: row.sampleId, position: [96, 2], returnPosition: ['95', 'Original'] }]);
    expect(plan.template?.rows[0]).toMatchObject({ id: row.id, autoSampler: { position: 2, returnPosition: null, probeDepthMmOverride: '0' } });
    expect(plan.template?.rows[1]).toBe(before.rows[1]);
    expect(before.rows[0]?.autoSampler?.position).toBe(96);
    const flush = changeSamplerRows(plan.template, samplerLayout({ ...next, flush: true }, capability), 'layout');
    expect(flush.replacements).toEqual([{ rowId: second.row.id, name: second.row.sampleId, returnPosition: ['13', 'Rinse Port'] }]);
  });

  it('adds a slot only when omitted, preserving touched or explicitly pasted row assignments', () => {
    const { template } = first();
    const second = addSampleRow(template);
    const third = addSampleRow(second.template);
    const extended = { ...third.template, rows: [template.rows[0]!, second.row, { ...third.row, autoSampler: { position: 87 } }] };
    const result = changeSamplerRows(extended, samplerLayout(active, capability), 'added', template);
    expect(result.template?.rows.map((row) => row.autoSampler?.position)).toEqual([undefined, 3, 87]);
    expect(result.replacements).toEqual([]);
  });

  it('does not convert hidden sampler headers or explicit invalid positions into another column', () => {
    const { template, row } = first();
    const anchor = { rowId: row.id, columnId: 'sampleId' };
    const hidden = samplePasteColumns(template, false, true);
    for (const name of ['autoSampler.position', 'asSampleCell', 'ASPROBEDEPTH (mm) *']) {
      const rejected = planSamplePaste(template, name + '\n13', hidden, anchor);
      expect(rejected.fatal).toContain('unknown, hidden, duplicate, or ambiguous');
      expect(rejected.template).toBe(template);
    }
    const visible = samplePasteColumns(template, false, true, undefined, undefined, samplerLayout(active, capability));
    const bad = planSamplePaste(template, 'Sample ID,Position [AutoSampler],asProbeDepth\nShould not overwrite,1,153', visible, anchor);
    expect(bad.issues.map(({ columnId }) => columnId)).toEqual(['autoSampler.position', 'autoSampler.probeDepthMmOverride']);
    expect(bad.template).toBe(template);
    const rounded = planSamplePaste(template, 'asProbeDepth\n152.00000000000000000000000000001', visible, anchor);
    expect(rounded.issues[0]?.columnId).toBe('autoSampler.probeDepthMmOverride');
    expect(rounded.template).toBe(template);
    const good = planSamplePaste(template, 'asSampleCell,asReturnCell,asProbeDepth,asSampleFill\n96,original,0,12.0000', visible, anchor);
    expect(good.template.rows[0]).toMatchObject({
      id: row.id, sampleId: row.sampleId,
      autoSampler: { position: 96, returnPosition: 'Original', probeDepthMmOverride: '0', fillSecondsOverride: '12.0000' },
    });
  });

  it('reports unfinished scalar text only while the accessory is enabled', () => {
    expect(samplerDraftIssues(active, { probeDepthMm: '12.' })).toMatchObject([
      { field: 'configuration.accessories.legacyAutoSampler.probeDepthMm' },
    ]);
    expect(samplerDraftIssues(active, { probeDepthMm: '152.00000000000000000000000000001' })).toHaveLength(1);
    expect(samplerDraftIssues(active, { probeDepthMm: '1.520000000000000000000000000000e2' })).toEqual([]);
    expect(samplerDraftIssues({ ...active, enabled: false }, { probeDepthMm: '12.' })).toEqual([]);
  });
});

describe('method-level sampler decimal wire', () => {
  it('keeps typed presence and composes valid dormant CLR boundary numbers with Sipper and optical fallback', () => {
    const minimum = '-79228162514264337593543950335', maximum = '79228162514264337593543950335';
    const sampler = { enabled: false, probeDepthMm: Number(minimum), fillSeconds: 0, delaySeconds: null };
    const companion = { probeDepthMm: minimum, fillSeconds: '0' };
    expect(consistentAutoSamplerProjection(sampler, companion)).toBe(true);
    for (const bad of [undefined, {}, { ...companion, delaySeconds: '0' }, { ...companion, position: '2' },
      { ...companion, fillSeconds: '0.0' }, { ...companion, probeDepthMm: '130' }])
      expect(consistentAutoSamplerProjection(sampler, bad)).toBe(false);
    expect(consistentAutoSamplerProjection({ enabled: false }, undefined)).toBe(true);
    expect(samplerTextForSettings(sampler, companion)).toEqual(companion);
    const configuration = defaultScanningQuant('Lambda 365+');
    configuration.acquisition.speedNmPerMin = Number(maximum);
    configuration.accessories = { legacyAutoSampler: sampler, sipper: { enabled: false, pumpSpeedRpm: Number(maximum) } };
    const command = { configuration, name: 'Offline numeric boundaries', autoSamplerDecimalText: companion,
      sipperDecimalText: { pumpSpeedRpm: maximum },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: maximum, analyticalWavelengthNm: '255' },
    };
    const wire = serializeScanningQuantDraft(command);
    expect(JSON.parse(wire)).toEqual(command);
    expect(wire).toContain('"probeDepthMm":' + minimum);
    expect(wire).toContain('"pumpSpeedRpm":' + maximum);
    expect(wire).toContain('"speedNmPerMin":' + maximum);
    expect(wire).not.toContain('e+28');
  });
});
