import { describe, expect, it } from 'vitest';
import { buildConflictComparisonRows } from './MethodVersionConflictDialog';
import { fieldsFromDetail, type EditableMethodDetail, type ScanMethodDetail } from './methodEditorStore';
import { defaultCalibration, type CalibrationSettings } from './calibrationDraft';
import { defaultScanningQuant } from './scanningQuantDraft';
import { defaultWavelengthQuant } from './wavelengthQuantDraft';
import type { SampleRow } from './methodSampleTemplate';
import type { Lambda35PeakCapabilities } from './methodApi';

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
    const ids = ['sampleId', 'type', 'description', 'factor', 'comments'];
    const defaults = ids.map(columnId => ({ columnId }));
    const capabilities = { speeds: [], measurementModes: [] } as unknown as Lambda35PeakCapabilities;
    const compare = (remote: typeof template, local: typeof template, original = template) => {
      const initial = { ...base, configuration: { ...base.configuration, sampleTemplate: original } };
      const server = { ...initial, draftVersion: 2, configuration: { ...initial.configuration, sampleTemplate: remote } };
      const working = { ...fieldsFromDetail(initial), sampleTemplate: local };
      return buildConflictComparisonRows(initial, server, working, capabilities).filter(row => row.hasDiff);
    };
    expect(compare(
      { ...template, display: { columns: [...defaults.slice(0, 4), { columnId: 'comments', hidden: true }] } },
      { ...template, display: { columns: defaults.map(item => item.columnId === 'factor'
        ? { ...item, precisionMode: 'DecimalPlaces', digits: 2 } : item) } },
    )).toMatchObject([
      { key: 'sampleDisplay.factor.配置', baseValue: '显示 · 自动（原样）', serverValue: '显示 · 自动（原样）',
        workingValue: '显示 · 2 位小数', serverChanged: false, workingChanged: true },
      { key: 'sampleDisplay.comments.配置', baseValue: '显示', serverValue: '隐藏', workingValue: '显示',
        serverChanged: true, workingChanged: false },
    ]);
    expect(compare({ ...template, display: { columns: defaults.map(item => ({
      ...item, hidden: false, precisionMode: null, digits: null,
    })) } }, template)).toEqual([]);
    expect(compare({ ...template, display: { columns: [defaults[0]!, defaults[1]!, defaults[4]!, defaults[2]!, defaults[3]!] } },
      template).map(row => row.key)).toEqual(['sampleDisplay.order']);
    const custom = { id: '39e63ffe-3b1a-4aee-b131-3e56d0062152', name: '浓度 2', kind: 'DataEntry',
      fieldType: 'Number', required: false, unit: 'mg/mL', choices: [] };
    expect(compare({ ...template, columns: [custom], display: { columns: [{ columnId: custom.id }, ...defaults] } },
      template).map(row => row.key)).toEqual(['sampleColumns.' + custom.id]);
    expect(compare({ ...template, columns: [custom], display: { columns: [
      { columnId: custom.id, hidden: true, precisionMode: 'SignificantFigures', digits: 4 }, ...defaults,
    ] } }, template)).toMatchObject([
      { key: 'sampleColumns.' + custom.id, serverChanged: true, workingChanged: false },
      { key: 'sampleDisplay.' + custom.id + '.配置', baseValue: '—', serverValue: '隐藏 · 4 位有效数字',
        workingValue: '—', serverChanged: true, workingChanged: false },
    ]);
    expect(compare({ ...template, columns: [custom], display: { columns: [...defaults,
      { columnId: custom.id, precisionMode: 'SignificantFigures', digits: 4 }] } },
      template, { ...template, columns: [custom] })).toMatchObject([
      { key: 'sampleColumns.' + custom.id, serverChanged: false, workingChanged: true },
      { key: 'sampleDisplay.' + custom.id + '.配置', serverValue: '显示 · 4 位有效数字', workingValue: '—',
        serverChanged: true, workingChanged: false },
    ]);
  });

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
      key: 'cycles', label: '扫描周期', baseValue: '2 次 · 连续扫描', serverValue: '3 次 · 连续扫描', workingChanged: false,
    })]);
    expect(changed(timed, withCycles({ count: 3, mode: 'Timed', interval: 10, unit: 's' }), {
      cycleCountInput: '04', cycleIntervalInput: '10.00',
    })).toEqual([expect.objectContaining({ key: 'cycles', baseValue: '2 次 · 定时间隔 · 10 s',
      serverValue: '3 次 · 定时间隔 · 10 s', workingValue: '4 次 · 定时间隔 · 10 s',
    })]);
    expect(changed(timed, timed, { cycleCountInput: '02', cycleIntervalInput: '10.00' })).toEqual([]);
    expect(changed(timed, timed, { cycleIntervalInput: '10.000000000000000001' })).toEqual([]);
    expect(changed(base, withCycles({ count: 1, mode: 'Immediate', interval: 31, unit: 'min' }))).toEqual([]);
    expect(changed(immediate, immediate, { cycleIntervalInput: '10.', cycleUnit: 'min' })).toEqual([]);
    expect(changed(timed, timed, { cycleIntervalInput: '10.' })[0]).toMatchObject({ workingValue: '2 次 · 定时间隔 · 10. s（无效）' });
    expect(changed(timed, timed, { cycleCountInput: '' })[0]).toMatchObject({ workingValue: '扫描次数：未填写（无效）' });
    expect(changed(timed, timed, { cycleUnit: 'min' })[0]).toMatchObject({ workingValue: '2 次 · 定时间隔 · 10 min' });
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
        key: 'preparationMode', label: '样品制备方式', baseValue: '手工浓度', serverValue: '手工浓度（保留制备配置）',
        workingValue: '手工浓度', serverChanged: true, workingChanged: false,
      })]);
      expect(buildConflictComparisonRows(remote, remote, fieldsFromDetail(remote), capabilities).filter(row => row.hasDiff)).toEqual([]);
    },
  );

  it.each(['ScanningQuant', 'WavelengthQuant'] as const)(
    'keeps exact server/local/base thresholds and unfinished responses on the same repeated-name UUID (%s)',
    (type) => {
      const base = fixture(type, savedCalibration);
      const remote = fixture(type, { ...savedCalibration, r2Limit: '0.9950000000000000000000000001',
        standards: [{ rowId: 'standard-2', response: '2.0000000000000000000000000001', excluded: false }, savedCalibration.standards[0]!] });
      const working = fieldsFromDetail(base);
      working.calibration = { ...working.calibration!, r2Limit: '0.9950000000000000000000000002',
        standards: [savedCalibration.standards[0]!, { rowId: 'standard-2', response: '2e', excluded: false }] };
      const changed = buildConflictComparisonRows(base, remote, working, capabilities).filter((row) => row.hasDiff);
      expect(changed).toEqual([
        { key: 'calibration.r2Limit', label: '校准 · R² 阈值', baseValue: '0.995',
          serverValue: '0.9950000000000000000000000001', workingValue: '0.9950000000000000000000000002',
          numeric: true, hasDiff: true, serverChanged: true, workingChanged: true },
        { key: 'calibration.standards.standard-2.response', label: '校准 · STD A (2/2) · 响应', baseValue: '2',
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
      ['calibration.checkR2', '启用', '启用', '停用'],
      ['calibration.intercept', '0', '0', '1e'],
      ['calibration.standards.standard-2.response', '—', '0', '—'],
      ['calibration.standards.standard-2.excluded', '停用', '启用', '停用'],
    ]);
  });

  it('caps individual standard comparison details and reports the omitted actual changes', () => {
    const many = Array.from({ length: 13 }, (_, index) => sample(`std-${index}`));
    const base = fixture('ScanningQuant', { ...savedCalibration, standards: [] }, many);
    const server = fixture('ScanningQuant', { ...savedCalibration,
      standards: many.map((item) => ({ rowId: item.id, response: '0', excluded: false })) }, many);
    const changed = buildConflictComparisonRows(base, server, fieldsFromDetail(base), capabilities).filter((row) => row.hasDiff);
    expect(changed).toHaveLength(13);
    expect(changed.at(-1)).toMatchObject({ key: 'calibration.standards.more', serverValue: '1 项变更', workingValue: '0 项变更' });
  });
});
