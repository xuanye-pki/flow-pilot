import { describe, expect, it } from 'vitest';
import { buildConflictComparisonRows } from './MethodVersionConflictDialog';
import { fieldsFromDetail, type EditableMethodDetail, type ScanMethodDetail } from '../store/methodEditorStore';
import { defaultCalibration, type CalibrationSettings } from '../domain/calibrationDraft';
import { defaultScanningQuant } from '../domain/scanningQuantDraft';
import { defaultWavelengthQuant } from '../domain/wavelengthQuantDraft';
import type { SampleRow } from '../domain/methodSampleTemplate';
import type { Lambda35PeakCapabilities } from '../api/methodApi';

describe('method conflict field comparison', () => {
  it('compares applied sample display by stable identity and effective settings', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Scan', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: 'MpWavelengthScan', draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak',
        acquisition: { startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
          measurementMode: 'Absorbance', slitBandwidthNm: 2, lampSwitchWavelengthNm: 340,
          uvLampEnabled: true, visibleLampEnabled: true },
        sampleTemplate: { columns: [], rows: [] },
      },
    };
    const template = base.configuration.sampleTemplate!;
    const ids = ['sampleId', 'type', 'description', 'factor'];
    const defaults = ids.map(columnId => ({ columnId }));
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    const compare = (remote: typeof template, local: typeof template, original = template) => {
      const initial = { ...base, configuration: { ...base.configuration, sampleTemplate: original } };
      const server = { ...initial, draftVersion: 2, configuration: { ...initial.configuration, sampleTemplate: remote } };
      const working = { ...fieldsFromDetail(initial), sampleTemplate: local };
      return buildConflictComparisonRows(initial, server, working, capabilities).filter(row => row.hasDiff);
    };
    expect(compare(
      { ...template, display: { columns: defaults.map(item => item.columnId === 'description'
        ? { ...item, hidden: true } : item) } },
      { ...template, display: { columns: defaults.map(item => item.columnId === 'factor'
        ? { ...item, precisionMode: 'DecimalPlaces', digits: 2 } : item) } },
    )).toMatchObject([
      { key: 'sampleDisplay.description.Format', baseValue: 'Visible', serverValue: 'Hidden', workingValue: 'Visible',
        serverChanged: true, workingChanged: false },
      { key: 'sampleDisplay.factor.Format', baseValue: 'Visible · Automatic (raw)', serverValue: 'Visible · Automatic (raw)',
        workingValue: 'Visible · 2 decimal places', serverChanged: false, workingChanged: true },
    ]);
    expect(compare({ ...template, display: { columns: defaults.map(item => ({
      ...item, hidden: false, precisionMode: null, digits: null,
    })) } }, template)).toEqual([]);
    expect(compare({ ...template, display: { columns: [defaults[0]!, defaults[1]!, defaults[3]!, defaults[2]!] } },
      template).map(row => row.key)).toEqual(['sampleDisplay.order']);
    const custom = { id: '39e63ffe-3b1a-4aee-b131-3e56d0062152', name: '浓度 2', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mg/mL', choices: [] };
    expect(compare({ ...template, columns: [custom], display: { columns: [{ columnId: custom.id }, ...defaults] } },
      template).map(row => row.key)).toEqual(['sampleColumns.' + custom.id]);
    expect(compare({ ...template, columns: [custom], display: { columns: [
      { columnId: custom.id, hidden: true, precisionMode: 'SignificantFigures', digits: 4 }, ...defaults,
    ] } }, template)).toMatchObject([
      { key: 'sampleColumns.' + custom.id, serverChanged: true, workingChanged: false },
      { key: 'sampleDisplay.' + custom.id + '.Format', baseValue: '—', serverValue: 'Hidden · 4 sig figs',
        workingValue: '—', serverChanged: true, workingChanged: false },
    ]);
    expect(compare({ ...template, columns: [custom], display: { columns: [...defaults,
      { columnId: custom.id, precisionMode: 'SignificantFigures', digits: 4 }] } },
      template, { ...template, columns: [custom] })).toMatchObject([
      { key: 'sampleColumns.' + custom.id, serverChanged: false, workingChanged: true },
      { key: 'sampleDisplay.' + custom.id + '.Format', serverValue: 'Visible · 4 sig figs', workingValue: '—',
        serverChanged: true, workingChanged: false },
    ]);
  });

  it('compares real reference speed, baselines, samples, and processing without a false key-order diff', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Reference', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 2, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 365',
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
      ['use100Baseline', 'Disabled', 'Enabled', 'Disabled'],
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
  it('compares active Scan cycles as one setting and preserves unfinished working input', () => {
    const base: ScanMethodDetail = {
      methodId: 'method', methodCode: 'M-001', name: 'Scan', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: { methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak',
        acquisition: { startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
          measurementMode: 'Absorbance', slitBandwidthNm: 2, lampSwitchWavelengthNm: 340, uvLampEnabled: true, visibleLampEnabled: true },
      },
    };
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    const withCycles = (cycles: ScanMethodDetail['configuration']['cycles'], draftVersion = 2): ScanMethodDetail =>
      ({ ...base, draftVersion, configuration: { ...base.configuration, cycles } });
    const changed = (original: ScanMethodDetail, server: ScanMethodDetail, edits: Partial<ReturnType<typeof fieldsFromDetail>> = {}) =>
      buildConflictComparisonRows(original, server, { ...fieldsFromDetail(original), ...edits }, capabilities).filter(row => row.hasDiff);
    const immediate = withCycles({ count: 2, mode: 'Immediate' });
    const timed = withCycles({ count: 2, mode: 'Timed', interval: 10, unit: 's' });
    expect(changed(immediate, withCycles({ count: 3, mode: 'Immediate' }))).toEqual([expect.objectContaining({
      key: 'cycles', label: 'Scan cycles', baseValue: '2 · Immediate', serverValue: '3 · Immediate', workingChanged: false,
    })]);
    expect(changed(timed, withCycles({ count: 3, mode: 'Timed', interval: 10, unit: 's' }), {
      cycleCountInput: '04', cycleIntervalInput: '10.00',
    })).toEqual([expect.objectContaining({ key: 'cycles', baseValue: '2 · Timed · 10 s',
      serverValue: '3 · Timed · 10 s', workingValue: '4 · Timed · 10 s',
    })]);
    expect(changed(timed, timed, { cycleCountInput: '02', cycleIntervalInput: '10.00' })).toEqual([]);
    expect(changed(timed, timed, { cycleIntervalInput: '10.000000000000000001' })).toEqual([]);
    expect(changed(base, withCycles({ count: 1, mode: 'Immediate', interval: 31, unit: 'min' }))).toEqual([]);
    expect(changed(immediate, immediate, { cycleIntervalInput: '10.', cycleUnit: 'min' })).toEqual([]);
    expect(changed(timed, timed, { cycleIntervalInput: '10.' })[0]).toMatchObject({ workingValue: '2 · Timed · 10. s (invalid)' });
    expect(changed(timed, timed, { cycleCountInput: '' })[0]).toMatchObject({ workingValue: 'Cycles: Not set (invalid)' });
    expect(changed(timed, timed, { cycleUnit: 'min' })[0]).toMatchObject({ workingValue: '2 · Timed · 10 min' });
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
      key, label: 'Sipper pump speed (rpm)', numeric: true,
      baseValue: '25', serverValue: '30.25', workingValue: '35.750',
      serverChanged: true, workingChanged: true, hasDiff: true,
    }]);
    const missing = withSpeed();
    expect(find(missing, missing)).toBeUndefined();
    expect(find(missing, withSpeed(30.25), '')).toMatchObject({
      baseValue: '—', serverValue: '30.25', workingValue: '(Empty)', hasDiff: true, workingChanged: true,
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

describe('Quant calibration conflict rows', () => {
  const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
  const sample = (id: string): SampleRow => ({ id, groupId: 'group', sampleId: 'STD A', type: 'Standard', description: null, comments: null, concentration: '2', factor: null, values: {} });
  const repeated = [sample('standard-1'), sample('standard-2')];
  const savedCalibration: CalibrationSettings = {
    ...defaultCalibration, standards: [
      { rowId: 'standard-1', response: '1', excluded: false },
      { rowId: 'standard-2', response: '2', excluded: false },
    ],
  };
  function fixture(type: 'ScanningQuant' | 'WavelengthQuant', calibration?: CalibrationSettings, rows = repeated): EditableMethodDetail {
    return {
      methodId: 'method', methodCode: 'M-001', name: 'Quant', createdAtUtc: '', updatedAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: { ...(type === 'ScanningQuant' ? defaultScanningQuant('Lambda 365+') : defaultWavelengthQuant('Lambda 365+')),
        sampleTemplate: { columns: [], rows }, ...(calibration ? { calibration } : {}) },
    };
  }

  it.each(['ScanningQuant', 'WavelengthQuant'] as const)(
    'shows the persisted sample preparation mode even when the sample rows match (%s)', (type) => {
      const base = fixture(type);
      const remote: EditableMethodDetail = { ...base, draftVersion: 2, configuration: { ...base.configuration,
        sampleTemplate: { ...base.configuration.sampleTemplate!, preparationMode: 'Concentration' },
      } };
      const local = fieldsFromDetail(base);
      const changed = buildConflictComparisonRows(base, remote, local, capabilities).filter(row => row.hasDiff);
      expect(changed).toEqual([expect.objectContaining({
        key: 'preparationMode', label: 'Preparation mode', baseValue: 'Manual concentration', serverValue: 'Manual concentration (preparation preserved)',
        workingValue: 'Manual concentration', serverChanged: true, workingChanged: false,
      })]);
      expect(buildConflictComparisonRows(remote, remote, fieldsFromDetail(remote), capabilities).filter(row => row.hasDiff)).toEqual([]);
    },
  );

  it.each(['ScanningQuant', 'WavelengthQuant'] as const)(
    'keeps exact server/local/base thresholds and unfinished responses on the same repeated-name UUID (%s)',
    (type) => {
      const base = fixture(type, savedCalibration);
      const remote = {
        ...base,
        configuration: {
          ...base.configuration,
          calibration: {
            ...savedCalibration, r2Limit: '0.9950000000000000000000000001',
            standards: [{ rowId: 'standard-2', response: '2.0000000000000000000000000001', excluded: false }, savedCalibration.standards[0]!],
          },
        },
      } as EditableMethodDetail;
      const working = fieldsFromDetail(base);
      working.calibration = { ...working.calibration!, r2Limit: '0.9950000000000000000000000002',
        standards: [savedCalibration.standards[0]!, { rowId: 'standard-2', response: '2e', excluded: false }] };
      const changed = buildConflictComparisonRows(base, remote, working, capabilities).filter((row) => row.hasDiff);
      expect(changed).toEqual([
        { key: 'calibration.r2Limit', label: 'Calibration · R² limit', baseValue: '0.995',
          serverValue: '0.9950000000000000000000000001', workingValue: '0.9950000000000000000000000002',
          numeric: true, hasDiff: true, serverChanged: true, workingChanged: true },
        { key: 'calibration.standards.standard-2.response', label: 'Calibration · STD A (2/2) · Response', baseValue: '2',
          serverValue: '2.0000000000000000000000000001', workingValue: '2e',
          numeric: true, hasDiff: true, serverChanged: true, workingChanged: true },
      ]);
    },
  );

  it('does not manufacture untouched default settings, differences for equivalent decimals or reordered responses, or orphan rows', () => {
    const missing = fixture('ScanningQuant');
    const legacy = buildConflictComparisonRows(missing, missing, fieldsFromDetail(missing), capabilities);
    expect(legacy.some((row) => row.key.startsWith('calibration.'))).toBe(false);

    const base = fixture('ScanningQuant', savedCalibration);
    const working = fieldsFromDetail(base);
    working.calibration = { ...working.calibration!, r2Limit: '9.950e-1',
      standards: [
        { rowId: 'standard-2', response: '2.00', excluded: false }, savedCalibration.standards[0]!,
        { rowId: 'removed-row', response: '25', excluded: true },
      ] };
    expect(buildConflictComparisonRows(base, base, working, capabilities).filter((row) => row.hasDiff)).toEqual([]);
  });

  it('separates missing from zero/true and shows actual disabled numeric text without substituting saved defaults', () => {
    const base = fixture('ScanningQuant', { ...savedCalibration, standards: [] });
    const remote = fixture('ScanningQuant', { ...savedCalibration, standards: [
      { rowId: 'standard-2', response: '0', excluded: true },
    ] });
    const working = fieldsFromDetail(base);
    working.calibration = { ...working.calibration!, checkR2: false, intercept: '1e' };
    const changed = buildConflictComparisonRows(base, remote, working, capabilities).filter((row) => row.hasDiff);
    expect(changed.map(({ key, baseValue, serverValue, workingValue }) => [key, baseValue, serverValue, workingValue])).toEqual([
      ['calibration.checkR2', 'Enabled', 'Enabled', 'Disabled'],
      ['calibration.intercept', '0', '0', '1e'],
      ['calibration.standards.standard-2.response', '—', '0', '—'],
      ['calibration.standards.standard-2.excluded', 'Disabled', 'Enabled', 'Disabled'],
    ]);
  });

  it('caps individual standard comparison details and reports the omitted actual changes', () => {
    const many = Array.from({ length: 13 }, (_, index) => sample(`std-${index}`));
    const base = fixture('ScanningQuant', { ...savedCalibration, standards: [] }, many);
    const server = fixture('ScanningQuant', { ...savedCalibration,
      standards: many.map((item) => ({ rowId: item.id, response: '0', excluded: false })) }, many);
    const changed = buildConflictComparisonRows(base, server, fieldsFromDetail(base), capabilities).filter((row) => row.hasDiff);
    expect(changed).toHaveLength(13);
    expect(changed.at(-1)).toMatchObject({ key: 'calibration.standards.more', serverValue: '1 changes', workingValue: '0 changes' });
  });
});

describe('Slice 20b conflict diff completeness', () => {
  const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
  const scanBase = (): ScanMethodDetail => ({
    methodId: 'method', methodCode: 'M-001', name: 'Scan', updatedAtUtc: '', createdAtUtc: '',
    description: null, acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
    effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
    configuration: {
      methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 365+',
      referenceAcquisition: {
        startWavelengthNm: 200, endWavelengthNm: 400, speedNmPerMin: 480,
        measurementMode: 'Absorbance', intervalNm: 1, slitBandwidthNm: 1, lampSwitchWavelengthNm: 319.2,
        uvLampEnabled: true, visibleLampEnabled: true,
      },
      sampleTemplate: { columns: [], rows: [] },
    },
  });

  it('compares sampleTemplate.replicatesPerSample without false diffs on null vs undefined', () => {
    const base = scanBase();
    const server: ScanMethodDetail = {
      ...base, draftVersion: 2,
      configuration: { ...base.configuration, sampleTemplate: { columns: [], rows: [], replicatesPerSample: 3 } },
    };
    const working = { ...fieldsFromDetail(base), sampleTemplate: { columns: [], rows: [], replicatesPerSample: 2 } };
    const changed = buildConflictComparisonRows(base, server, working, capabilities).filter(row => row.hasDiff);
    expect(changed).toEqual([{
      key: 'replicatesPerSample', label: 'Replicates per sample', numeric: true,
      baseValue: '—', serverValue: '3', workingValue: '2',
      serverChanged: true, workingChanged: true, hasDiff: true,
    }]);

    const withNull: ScanMethodDetail = {
      ...base, draftVersion: 2,
      configuration: { ...base.configuration, sampleTemplate: { columns: [], rows: [], replicatesPerSample: null } },
    };
    expect(buildConflictComparisonRows(base, withNull, fieldsFromDetail(base), capabilities)
      .some(row => row.key === 'replicatesPerSample')).toBe(false);
  });

  it('compares WavelengthQuant scalar fields without false diffs on unchanged/reordered keys', () => {
    const w1 = { id: 'w-1', wavelengthNm: 260 };
    const w2 = { id: 'w-2', wavelengthNm: 280 };
    const quantBase = {
      componentName: 'dsDNA', concentrationUnit: 'ng/µL', ordinateMode: 'Wavelength', baselineMode: 'None',
      signalEndWavelengthId: null, basePoint1WavelengthId: null, basePoint2WavelengthId: null,
    };
    const wqConfig = {
      ...defaultWavelengthQuant('Lambda 365+'),
      wavelengths: [w1, w2],
      analyticalWavelengthId: w1.id,
      quant: quantBase,
    };
    const base: EditableMethodDetail = {
      methodId: 'method', methodCode: 'M-WQ', name: 'WQ', updatedAtUtc: '', createdAtUtc: '',
      description: null, acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      configuration: wqConfig,
    };
    const server: EditableMethodDetail = {
      ...base, draftVersion: 2,
      configuration: {
        ...wqConfig,
        quant: {
          baselineMode: 'OnePoint', ordinateMode: 'PeakHeight',
          concentrationUnit: 'µg/mL', componentName: 'RNA',
          basePoint2WavelengthId: null, basePoint1WavelengthId: null, signalEndWavelengthId: null,
        },
      },
    };
    const working = fieldsFromDetail(base);
    working.wavelengthQuant = {
      ...working.wavelengthQuant!,
      quant: {
        ...quantBase,
        componentName: '  Protein  ',
        concentrationUnit: 'mg/L',
        ordinateMode: 'PeakArea',
        baselineMode: 'TwoPoint',
      },
    };
    const changed = buildConflictComparisonRows(base, server, working, capabilities).filter(row => row.hasDiff);
    expect(changed).toEqual([
      { key: 'componentName', label: 'Analyte name', baseValue: 'dsDNA', serverValue: 'RNA', workingValue: 'Protein',
        serverChanged: true, workingChanged: true, hasDiff: true },
      { key: 'concentrationUnit', label: 'Concentration unit', baseValue: 'ng/µL', serverValue: 'µg/mL', workingValue: 'mg/L',
        serverChanged: true, workingChanged: true, hasDiff: true },
      { key: 'ordinateMode', label: 'Signal type', baseValue: 'Wavelength', serverValue: 'PeakHeight', workingValue: 'PeakArea',
        serverChanged: true, workingChanged: true, hasDiff: true },
      { key: 'baselineMode', label: 'Baseline mode', baseValue: 'None', serverValue: 'OnePoint', workingValue: 'TwoPoint',
        serverChanged: true, workingChanged: true, hasDiff: true },
    ]);

    const reordered: EditableMethodDetail = {
      ...base, draftVersion: 2,
      configuration: {
        ...wqConfig,
        quant: {
          basePoint2WavelengthId: null, basePoint1WavelengthId: null, signalEndWavelengthId: null,
          baselineMode: 'None', ordinateMode: 'Wavelength', concentrationUnit: 'ng/µL', componentName: 'dsDNA',
        },
      },
    };
    expect(buildConflictComparisonRows(base, reordered, fieldsFromDetail(base), capabilities).filter(row => row.hasDiff))
      .toEqual([]);
  });

  it.each(['WavelengthProgram', 'WavelengthQuant'] as const)(
    'compares wavelengthRows by stable id instead of a flat joined string (%s)', (methodType) => {
      const w1 = { id: 'w-1', wavelengthNm: 260 };
      const w2 = { id: 'w-2', wavelengthNm: 280 };
      const w3 = { id: 'w-3', wavelengthNm: 320 };
      const makeDetail = (wavelengths: Array<{ id: string; wavelengthNm: number }>, draftVersion = 1): EditableMethodDetail => ({
        methodId: 'method', methodCode: 'M-WL', name: 'WL', updatedAtUtc: '', createdAtUtc: '',
        description: null, acquisitionType: null, draftVersion, hasUnpublishedChanges: true,
        effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
        configuration: methodType === 'WavelengthProgram'
          ? { methodType: 'WavelengthProgram', schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths }
          : { ...defaultWavelengthQuant('Lambda 365+'), wavelengths, analyticalWavelengthId: w1.id },
      });
      const base = makeDetail([w1, w2]);

      // Equivalent decimals produce no diff and no flat 'wavelengths' row.
      const equivalent = fieldsFromDetail(base);
      equivalent.wavelengthRows = [{ id: 'w-1', input: '2.60e2' }, { id: 'w-2', input: '280.00' }];
      const allEqRows = buildConflictComparisonRows(base, base, equivalent, capabilities);
      expect(allEqRows.some(row => row.key === 'wavelengths')).toBe(false);
      expect(allEqRows.filter(row => row.hasDiff)).toEqual([]);

      // Inserting a row before w1 isolates the new id without flagging w1/w2 as modified.
      const inserted = makeDetail([w3, w1, w2], 2);
      const insertedDiff = buildConflictComparisonRows(base, inserted, fieldsFromDetail(base), capabilities)
        .filter(row => row.hasDiff);
      expect(insertedDiff).toMatchObject([
        { key: 'wavelengthRows.w-3', baseValue: '—', serverValue: '320 nm', workingValue: '—',
          serverChanged: true, workingChanged: false },
      ]);

      // Reordering and single-row edit isolate order + edited UUID.
      const reordered = makeDetail([w2, w1], 2);
      const edited = fieldsFromDetail(base);
      edited.wavelengthRows = [{ id: 'w-1', input: '265' }, { id: 'w-2', input: '280' }];
      const combinedDiff = buildConflictComparisonRows(base, reordered, edited, capabilities).filter(row => row.hasDiff);
      expect(combinedDiff).toMatchObject([
        ...(methodType === 'WavelengthQuant' ? [{
          key: 'analyticalWavelengthId', baseValue: '260 nm (w-1)', serverValue: '260 nm (w-1)', workingValue: '265 nm (w-1)',
          serverChanged: false, workingChanged: true,
        }] : []),
        { key: 'wavelengthRows.order', baseValue: 'Original order', serverValue: 'Reordered', workingValue: 'Original order',
          serverChanged: true, workingChanged: false },
        { key: 'wavelengthRows.w-1.Wavelength', baseValue: '260 nm', serverValue: '260 nm', workingValue: '265 nm',
          serverChanged: false, workingChanged: true },
      ]);
    },
  );

  it('compares all accessories fields with draft precision and no false diffs on reordered keys or null/undefined', () => {
    const baseAccessories = {
      linearCellChanger: {
        enabled: true, slotCount: 8, enabledSlots: [1, 2, 3], autozeroEveryCell: true, autozeroCell: 1, description: 'LCC',
      },
      legacyAutoSampler: {
        enabled: true, model: 'S23', trayPositions: 60, autozeroPosition: 1, probeDepthMm: 130,
        flush: true, fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4, description: 'AS',
      },
      peltier: {
        enabled: true, kind: 'PTCK', targetTemperatureC: 25, description: 'Peltier',
        routine: { temperatureControl: true, externalProbe: false },
        ptck: {
          errorRangeC: 0.2, monitor: 'Block', displayBlock: true, displayProbe1: false, displayProbe2: false, predicted: false,
          correction: {
            startC: 20, endC: 80, intervalC: 10, errorRangeC: 0.5, probe: 'Probe1', precise: true,
            rateCPerMin: 1, holdMinutes: 2, waitMinutes: 3,
          },
        },
      },
      sipper: {
        enabled: true, flush: true, promptBeforeFlushing: false,
        fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4, pumpSpeedRpm: 25, description: 'Sipper',
      },
      stirrer: { enabled: true, speed: 'High', description: 'Mix' },
    };
    const base: ScanMethodDetail = { ...scanBase(), configuration: { ...scanBase().configuration, accessories: baseAccessories } };

    // Reordered keys + equivalent decimal drafts produce zero diffs.
    const reordered: ScanMethodDetail = {
      ...base, draftVersion: 2,
      configuration: {
        ...base.configuration,
        accessories: {
          stirrer: { description: 'Mix', speed: 'High', enabled: true },
          sipper: {
            description: 'Sipper', pumpSpeedRpm: 25, delaySeconds: 4, purgeSeconds: 3, fillSeconds: 2,
            promptBeforeFlushing: false, flush: true, enabled: true,
          },
          peltier: {
            ptck: {
              correction: {
                waitMinutes: 3, holdMinutes: 2, rateCPerMin: 1, precise: true, probe: 'Probe1',
                errorRangeC: 0.5, intervalC: 10, endC: 80, startC: 20,
              },
              predicted: false, displayProbe2: false, displayProbe1: false, displayBlock: true, monitor: 'Block', errorRangeC: 0.2,
            },
            routine: { externalProbe: false, temperatureControl: true },
            description: 'Peltier', targetTemperatureC: 25, kind: 'PTCK', enabled: true,
          },
          legacyAutoSampler: {
            description: 'AS', delaySeconds: 4, purgeSeconds: 3, fillSeconds: 2, flush: true,
            probeDepthMm: 130, autozeroPosition: 1, trayPositions: 60, model: 'S23', enabled: true,
          },
          linearCellChanger: {
            description: 'LCC', autozeroCell: 1, autozeroEveryCell: true, enabledSlots: [1, 2, 3], slotCount: 8, enabled: true,
          },
        },
      },
    };
    const eqWorking = fieldsFromDetail(base);
    eqWorking.samplerDraftInputs = { probeDepthMm: '1.30e2', fillSeconds: '2.00' };
    eqWorking.temperatureDraftInputs = { targetTemperatureC: '25.00', 'ptck.correction.rateCPerMin': '1.0' };
    eqWorking.sipperDrafts = { fillSeconds: '2.0', pumpSpeedRpm: '2.5e1' };
    expect(buildConflictComparisonRows(base, reordered, eqWorking, capabilities).filter(row => row.hasDiff)).toEqual([]);

    // Mutations across every accessory group appear with exact values.
    const server: ScanMethodDetail = {
      ...base, draftVersion: 2,
      configuration: {
        ...base.configuration,
        accessories: {
          linearCellChanger: { ...baseAccessories.linearCellChanger, slotCount: 6, enabledSlots: [1, 2], autozeroEveryCell: false, autozeroCell: 2, description: 'LCC2' },
          legacyAutoSampler: { ...baseAccessories.legacyAutoSampler, model: 'S45', trayPositions: 120, autozeroPosition: 2, flush: false, purgeSeconds: 5, delaySeconds: 6, description: 'AS2' },
          peltier: {
            ...baseAccessories.peltier, kind: 'Routine', description: 'P2',
            routine: { temperatureControl: false, externalProbe: true },
            ptck: {
              ...baseAccessories.peltier.ptck, errorRangeC: 0.3, monitor: 'Probe1', displayBlock: false, displayProbe1: true, displayProbe2: true, predicted: true,
              correction: {
                ...baseAccessories.peltier.ptck.correction,
                startC: 25, endC: 85, intervalC: 5, errorRangeC: 0.4, probe: 'Probe2', precise: false, holdMinutes: 4, waitMinutes: 5,
              },
            },
          },
          sipper: { ...baseAccessories.sipper, enabled: false, flush: false, promptBeforeFlushing: true, purgeSeconds: 7, delaySeconds: 8, description: 'S2' },
          stirrer: { enabled: false, speed: 'Low', description: 'M2' },
        },
      },
    };
    const working = fieldsFromDetail(base);
    working.samplerDraftInputs = { probeDepthMm: '131.25' };
    working.temperatureDraftInputs = { targetTemperatureC: '37.50', 'ptck.correction.rateCPerMin': '2.5' };
    working.sipperDrafts = { fillSeconds: '2.500' };
    const changed = buildConflictComparisonRows(base, server, working, capabilities).filter(row => row.hasDiff);
    const byKey = new Map(changed.map(row => [row.key, row]));

    expect(byKey.get('accessories.linearCellChanger.slotCount')).toMatchObject({ baseValue: '8', serverValue: '6', serverChanged: true });
    expect(byKey.get('accessories.linearCellChanger.enabledSlots')).toMatchObject({ baseValue: '[1,2,3]', serverValue: '[1,2]', serverChanged: true });
    expect(byKey.get('accessories.linearCellChanger.autozeroEveryCell')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.linearCellChanger.autozeroCell')).toMatchObject({ baseValue: '1', serverValue: '2', serverChanged: true });
    expect(byKey.get('accessories.linearCellChanger.description')).toMatchObject({ baseValue: 'LCC', serverValue: 'LCC2', serverChanged: true });

    expect(byKey.get('accessories.legacyAutoSampler.model')).toMatchObject({ baseValue: 'S23', serverValue: 'S45', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.trayPositions')).toMatchObject({ baseValue: '60', serverValue: '120', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.autozeroPosition')).toMatchObject({ baseValue: '1', serverValue: '2', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.probeDepthMm')).toMatchObject({ baseValue: '130', serverValue: '130', workingValue: '131.25', workingChanged: true, numeric: true });
    expect(byKey.get('accessories.legacyAutoSampler.flush')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.purgeSeconds')).toMatchObject({ baseValue: '3', serverValue: '5', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.delaySeconds')).toMatchObject({ baseValue: '4', serverValue: '6', serverChanged: true });
    expect(byKey.get('accessories.legacyAutoSampler.description')).toMatchObject({ baseValue: 'AS', serverValue: 'AS2', serverChanged: true });

    expect(byKey.get('accessories.peltier.kind')).toMatchObject({ baseValue: 'PTCK', serverValue: 'Routine', serverChanged: true });
    expect(byKey.get('accessories.peltier.targetTemperatureC')).toMatchObject({ baseValue: '25', workingValue: '37.50', workingChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.description')).toMatchObject({ baseValue: 'Peltier', serverValue: 'P2', serverChanged: true });
    expect(byKey.get('accessories.peltier.routine.temperatureControl')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.routine.externalProbe')).toMatchObject({ baseValue: 'Disabled', serverValue: 'Enabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.errorRangeC')).toMatchObject({ baseValue: '0.2', serverValue: '0.3', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.monitor')).toMatchObject({ baseValue: 'Block', serverValue: 'Probe1', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.displayBlock')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.displayProbe1')).toMatchObject({ baseValue: 'Disabled', serverValue: 'Enabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.displayProbe2')).toMatchObject({ baseValue: 'Disabled', serverValue: 'Enabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.predicted')).toMatchObject({ baseValue: 'Disabled', serverValue: 'Enabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.correction.startC')).toMatchObject({ baseValue: '20', serverValue: '25', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.endC')).toMatchObject({ baseValue: '80', serverValue: '85', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.intervalC')).toMatchObject({ baseValue: '10', serverValue: '5', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.errorRangeC')).toMatchObject({ baseValue: '0.5', serverValue: '0.4', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.probe')).toMatchObject({ baseValue: 'Probe1', serverValue: 'Probe2', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.correction.precise')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.peltier.ptck.correction.rateCPerMin')).toMatchObject({ baseValue: '1', workingValue: '2.5', workingChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.holdMinutes')).toMatchObject({ baseValue: '2', serverValue: '4', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.peltier.ptck.correction.waitMinutes')).toMatchObject({ baseValue: '3', serverValue: '5', serverChanged: true, numeric: true });

    expect(byKey.get('accessories.sipper.enabled')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.sipper.flush')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.sipper.promptBeforeFlushing')).toMatchObject({ baseValue: 'Disabled', serverValue: 'Enabled', serverChanged: true });
    expect(byKey.get('accessories.sipper.fillSeconds')).toMatchObject({ baseValue: '2', workingValue: '2.500', workingChanged: true, numeric: true });
    expect(byKey.get('accessories.sipper.purgeSeconds')).toMatchObject({ baseValue: '3', serverValue: '7', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.sipper.delaySeconds')).toMatchObject({ baseValue: '4', serverValue: '8', serverChanged: true, numeric: true });
    expect(byKey.get('accessories.sipper.description')).toMatchObject({ baseValue: 'Sipper', serverValue: 'S2', serverChanged: true });

    expect(byKey.get('accessories.stirrer.enabled')).toMatchObject({ baseValue: 'Enabled', serverValue: 'Disabled', serverChanged: true });
    expect(byKey.get('accessories.stirrer.speed')).toMatchObject({ baseValue: 'High', serverValue: 'Low', serverChanged: true });
    expect(byKey.get('accessories.stirrer.description')).toMatchObject({ baseValue: 'Mix', serverValue: 'M2', serverChanged: true });

    // Null vs undefined on optional accessory fields produces no false diffs.
    const emptyBase = scanBase();
    const nullAccessories: ScanMethodDetail = {
      ...emptyBase, draftVersion: 2,
      configuration: {
        ...emptyBase.configuration,
        accessories: { linearCellChanger: null, legacyAutoSampler: null, peltier: null, sipper: null, stirrer: null },
      },
    };
    expect(buildConflictComparisonRows(emptyBase, nullAccessories, fieldsFromDetail(emptyBase), capabilities).filter(row => row.hasDiff))
      .toEqual([]);
  });
});
