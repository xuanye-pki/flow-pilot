import { describe, expect, it } from 'vitest';
import { buildConflictComparisonRows } from './MethodVersionConflictDialog';
import { fieldsFromDetail, type ScanMethodDetail } from './methodEditorStore';
import type { Lambda35PeakCapabilities } from './methodApi';

describe('method conflict field comparison', () => {
  it('compares real reference speed, baselines, samples, and processing without a false key-order diff', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Reference', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 2, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 45',
        referenceAcquisition: {
          startWavelengthNm: 600, endWavelengthNm: 250, speedNmPerMin: 480,
          measurementMode: 'E1', intervalNm: 1, slitBandwidthNm: 2, lampSwitchWavelengthNm: null,
          uvLampEnabled: true, visibleLampEnabled: false,
        },
        sampleTemplate: { columns: [], rows: [{
          id: 's1', sampleId: 'S01', type: 'Sample', groupId: null,
          description: null, comments: null, factor: '1.00', concentration: null, values: { a: 'a', b: 'b' },
        }] },
        processing: { preProcessChain: [{
          id: 'processing-1', type: 'Arithmetic', name: 'Arithmetic 1', enabled: true,
          parameters: { operator: '*', value: '1.10' }, dependsOn: [],
        }], postProcessChain: [] },
      },
    };
    const server: ScanMethodDetail = { ...base, draftVersion: 3, configuration: {
      ...base.configuration, use100Baseline: true,
      referenceAcquisition: { ...base.configuration.referenceAcquisition!, speedNmPerMin: 600 },
      sampleTemplate: { columns: [], rows: [{
        ...base.configuration.sampleTemplate!.rows[0]!, factor: '1.01', values: { b: 'b', a: 'a' },
      }] },
    } };
    const working = fieldsFromDetail(base);
    working.sampleTemplate = { columns: [], rows: [{ ...working.sampleTemplate!.rows[0]!, factor: '1.02500' }] };
    working.processing = { preProcessChain: [{ ...working.processing!.preProcessChain[0]!, parameters: { value: '1.25', operator: '*' } }], postProcessChain: [] };
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    const changed = buildConflictComparisonRows(base, server, working, capabilities).filter((row) => row.hasDiff);
    expect(changed.map(({ key, baseValue, serverValue, workingValue }) => [key, baseValue, serverValue, workingValue])).toEqual([
      ['scanSpeedCode', '480 nm/min', '600 nm/min', '480 nm/min'],
      ['use100Baseline', '停用', '启用', '停用'],
      ['sampleRows.s1.factor', '1.00', '1.01', '1.02500'],
      ['preProcessChain.processing-1.parameters.value', '1.10', '1.10', '1.25'],
    ]);
  });
  it('distinguishes later unfinished or more precise Scan input from equivalent complete decimals', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Scan', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: 'MpWavelengthScan', draftVersion: 2, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak',
        acquisition: {
          startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
          measurementMode: 'Absorbance', slitBandwidthNm: 2, lampSwitchWavelengthNm: 340,
          uvLampEnabled: true, visibleLampEnabled: true,
        },
      },
    };
    const server: ScanMethodDetail = { ...base, draftVersion: 3, configuration: {
      ...base.configuration, acquisition: { ...base.configuration.acquisition!, startWavelengthNm: 610 },
    } };
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    for (const [input, display, workingChanged] of [
      ['600.', '600.', true],
      ['600.0000000000000000000000001', '600.0000000000000000000000001 nm', true],
      ['6.000e2', '600 nm', false],
    ] as const) {
      const working = { ...fieldsFromDetail(base), startWavelengthInput: input };
      const row = buildConflictComparisonRows(base, server, working, capabilities)
        .find(candidate => candidate.key === 'startWavelengthNm');
      expect(row).toMatchObject({ baseValue: '600 nm', serverValue: '610 nm', workingValue: display,
        serverChanged: true, workingChanged, hasDiff: true });
    }
  });
  it('compares the Sipper pump setting without replacing raw or missing input', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Sipper scan', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 365+',
        referenceAcquisition: {
          startWavelengthNm: 200, endWavelengthNm: 400, speedNmPerMin: 480,
          measurementMode: 'Absorbance', intervalNm: 1, slitBandwidthNm: 1, lampSwitchWavelengthNm: 319.2,
          uvLampEnabled: true, visibleLampEnabled: true,
        },
        accessories: { sipper: { enabled: true, pumpSpeedRpm: 25 } },
      },
    };
    const withSpeed = (pumpSpeedRpm?: number): ScanMethodDetail => ({
      ...base, draftVersion: 2,
      configuration: { ...base.configuration, accessories: { sipper: { enabled: true, pumpSpeedRpm } } },
    });
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    const key = 'accessories.sipper.pumpSpeedRpm';
    const compare = (from: ScanMethodDetail, remote: ScanMethodDetail, raw?: string) => {
      const working = fieldsFromDetail(from);
      if (raw !== undefined) working.sipperDrafts = { pumpSpeedRpm: raw };
      return buildConflictComparisonRows(from, remote, working, capabilities);
    };
    const find = (from: ScanMethodDetail, remote: ScanMethodDetail, raw?: string) =>
      compare(from, remote, raw).find(row => row.key === key);

    const both = compare(base, withSpeed(30.25), '35.750').filter(row => row.hasDiff);
    expect(both).toEqual([{
      key, label: 'Sipper 泵速 (rpm)', numeric: true,
      baseValue: '25', serverValue: '30.25', workingValue: '35.750',
      serverChanged: true, workingChanged: true, hasDiff: true,
    }]);
    const missing = withSpeed();
    expect(find(missing, missing)).toBeUndefined();
    expect(find(missing, withSpeed(30.25), '')).toMatchObject({
      baseValue: '—', serverValue: '30.25', workingValue: '未填写', hasDiff: true, workingChanged: true,
    });
    expect(find(base, withSpeed(25), '2.500e1')).toMatchObject({
      baseValue: '25', serverValue: '25', workingValue: '2.500e1', hasDiff: false,
    });
    expect(find(base, withSpeed(25), '25.')).toMatchObject({
      workingValue: '25.', hasDiff: true, workingChanged: true,
    });
    expect(find(base, withSpeed(25), '25.0000000000000000000000001')).toMatchObject({
      workingValue: '25.0000000000000000000000001', hasDiff: true, workingChanged: true,
    });
  });
});
