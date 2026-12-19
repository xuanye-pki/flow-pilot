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
});
