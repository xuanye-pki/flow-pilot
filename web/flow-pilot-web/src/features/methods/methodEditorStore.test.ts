import { describe, expect, it, vi } from 'vitest';
import type {
  Lambda35PeakCapabilities,
  MethodValidationResult,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
} from './methodApi';
import { createMethodEditorController } from './methodEditorStore';

const capabilitiesFixture: Lambda35PeakCapabilities = {
  targetModel: 'Lambda 35 Peak',
  acquisitionType: 'MpWavelengthScan',
  minWavelengthNm: 190,
  maxWavelengthNm: 1100,
  wavelengthMaxDecimals: 2,
  minIntervalNm: 0.05,
  maxIntervalNm: 10,
  intervalMaxDecimals: 2,
  maxExpectedPointCount: 100000,
  minLampSwitchWavelengthNm: 280,
  maxLampSwitchWavelengthNm: 450,
  defaultLampSwitchWavelengthNm: 340,
  speeds: [
    { code: 0, speedNmPerMin: 7.5, minIntervalNm: 0.05, maxIntervalNm: 10, label: '0 · 7.5 nm/min' },
    { code: 7, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '7 · 480 nm/min' },
  ],
  slits: [
    { bandwidthNm: 0.5, protocolPositionIndex: 0, label: '0.5 nm' },
    { bandwidthNm: 1.0, protocolPositionIndex: 1, label: '1.0 nm' },
    { bandwidthNm: 2.0, protocolPositionIndex: 2, label: '2.0 nm' },
    { bandwidthNm: 4.0, protocolPositionIndex: 3, label: '4.0 nm' },
  ],
  measurementModes: [
    { value: 'Absorbance', label: '吸光度 (A)', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: '透射率 (%T)', unit: '%T', enabled: false },
  ],
};

function makeMethodDetail(overrides: Partial<WavelengthScanMethodDetail> = {}): WavelengthScanMethodDetail {
  return {
    methodId: 'method-1',
    methodCode: 'M-001',
    name: '标准吸光度扫描',
    description: '初始说明',
    acquisitionType: 'MpWavelengthScan',
    draftVersion: 1,
    draftParameters: {
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 2,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    },
    effectiveLampSwitchWavelengthNm: 340,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    createdAtUtc: '2026-12-07T08:00:00Z',
    updatedAtUtc: '2026-12-07T08:00:00Z',
    ...overrides,
  };
}

describe('methodEditorStore', () => {
  it('tracks dirty state, invalidates validation on edit, and prevents duplicate concurrent submissions', async () => {
    const detail = makeMethodDetail();
    let resolveSave!: (value: WavelengthScanMethodDetail) => void;
    const saveDraft = vi.fn(() => new Promise<WavelengthScanMethodDetail>((resolve) => {
      resolveSave = resolve;
    }));
    const validate = vi.fn(async (): Promise<MethodValidationResult> => ({
      isValid: true,
      expectedPointCount: 201,
      effectiveLampSwitchWavelengthNm: 340,
      issues: [],
    }));
    const publish = vi.fn(async (): Promise<WavelengthScanMethodRevision> => ({
      revisionId: 'rev-1',
      methodId: 'method-1',
      methodCode: 'M-001',
      methodName: '标准吸光度扫描',
      methodDescription: '初始说明',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 2,
      parameters: detail.draftParameters,
      effectiveLampSwitchWavelengthNm: 340,
      expectedPointCount: 201,
      scanSpeedNmPerMin: 480,
      resultUnit: 'A',
      semanticDigest: 'digest',
      publishedAtUtc: '2026-12-07T08:10:00Z',
    }));

    const onMetaChange = vi.fn();
    const controller = createMethodEditorController(
      'method-1',
      {
        getCapabilities: vi.fn(async () => capabilitiesFixture),
        list: vi.fn(),
        create: vi.fn(),
        getMethod: vi.fn(async () => detail),
        saveDraft,
        validate,
        publish,
        listRevisions: vi.fn(),
        getRevision: vi.fn(),
      },
      onMetaChange,
    );

    await controller.load();
    expect(controller.store.getState().loadState).toBe('ready');
    expect(controller.session.closeState()).toBe('clean');

    await controller.validate();
    expect(controller.store.getState().currentValidation?.isValid).toBe(true);

    controller.setField('startWavelengthInput', '700');
    expect(controller.session.closeState()).toBe('dirty');
    expect(controller.store.getState().currentValidation).toBeNull();
    expect(onMetaChange).toHaveBeenLastCalledWith({ title: '标准吸光度扫描', dirty: true });

    const p1 = controller.saveDraft();
    const p2 = controller.saveDraft();
    expect(saveDraft).toHaveBeenCalledTimes(1);
    expect(controller.session.closeState()).toBe('saving');

    resolveSave(makeMethodDetail({
      draftVersion: 2,
      draftParameters: { ...detail.draftParameters, startWavelengthNm: 700 },
    }));
    expect(await p1).toBe(true);
    expect(await p2).toBe(false);
    expect(controller.session.closeState()).toBe('clean');
    expect(onMetaChange).toHaveBeenLastCalledWith({ title: '标准吸光度扫描', dirty: false });
  });
});
