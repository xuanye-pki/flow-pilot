import { describe, expect, it, vi } from 'vitest';
import {
  MethodCommandError,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type MethodValidationResult,
  type WavelengthScanMethodRevision,
} from './methodApi';
import { createMethodEditorController, scanConfiguration, type ScanMethodDetail } from './methodEditorStore';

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
    { value: 'PercentTransmittance', label: '透射率 (%T)', unit: '%T', enabled: true },
  ],
};

function makeMethodDetail(overrides: Partial<ScanMethodDetail> = {}): ScanMethodDetail {
  return {
    methodId: 'method-1',
    methodCode: 'M-001',
    name: '标准吸光度扫描',
    description: '初始说明',
    acquisitionType: 'MpWavelengthScan',
    draftVersion: 1,
    configuration: scanConfiguration({
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 2,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    }),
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
  it('replays an uncertain first save without overwriting newer edits or creating a second identity', async () => {
    const persisted = makeMethodDetail({ name: '首存草稿' });
    const create = vi.fn()
      .mockRejectedValueOnce(new TypeError('lost response'))
      .mockResolvedValueOnce(persisted);
    const controller = createMethodEditorController({ methodType: 'Scan', name: '首存草稿' }, {
      getCapabilities: vi.fn(async () => capabilitiesFixture), create,
      list: vi.fn(), getMethod: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    await controller.load();
    expect(await controller.saveDraft()).toBe(false);
    controller.setField('startWavelengthInput', '710');
    expect(await controller.saveDraft()).toBe(true);
    expect(create.mock.calls.map(([payload]) => payload)).toEqual([
      expect.objectContaining({ requestId: expect.any(String) }),
      create.mock.calls[0][0],
    ]);
    expect(controller.store.getState().methodId).toBe(persisted.methodId);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('reuses an uncertain Save As request and retains later edits in the original draft', async () => {
    const persisted = makeMethodDetail({ methodId: 'method-copy', name: '副本' });
    const create = vi.fn().mockRejectedValueOnce(new TypeError('lost response')).mockResolvedValueOnce(persisted);
    const controller = createMethodEditorController('method-1', {
      getCapabilities: vi.fn(async () => capabilitiesFixture), create,
      list: vi.fn(), getMethod: vi.fn(async () => makeMethodDetail()), saveDraft: vi.fn(), validate: vi.fn(),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    await controller.load();
    expect(await controller.saveAsNewDraft('副本')).toBeNull();
    controller.setField('startWavelengthInput', '710');
    expect(await controller.saveAsNewDraft('另一份')).toEqual(persisted);
    expect(create.mock.calls[1][0]).toEqual(create.mock.calls[0][0]);
    expect(create.mock.calls[0][0]).toMatchObject({ name: '副本', requestId: expect.any(String) });
    expect(controller.store.getState().methodId).toBe('method-1');
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('reconciles an uncertain publish with the same request and keeps newer edits on their original draft version', async () => {
    const draft = makeMethodDetail();
    const newerDraft = makeMethodDetail({ draftVersion: 2, name: '由另一个编辑器更改' });
    const revision: WavelengthScanMethodRevision = {
      revisionId: 'rev-1', methodId: draft.methodId, methodCode: draft.methodCode, methodName: draft.name, methodDescription: draft.description,
      acquisitionType: 'MpWavelengthScan', revisionNumber: 1, draftVersion: 1,
      parameters: draft.configuration.acquisition, effectiveLampSwitchWavelengthNm: 340, expectedPointCount: 201,
      scanSpeedNmPerMin: 480, resultUnit: 'A', semanticDigest: 'original', publishedAtUtc: '2026-12-07T08:10:00Z',
    };
    let resolveReplay!: (value: WavelengthScanMethodRevision) => void;
    const publish = vi.fn()
      .mockRejectedValueOnce(new TypeError('lost response'))
      .mockImplementationOnce(() => new Promise<WavelengthScanMethodRevision>((resolve) => { resolveReplay = resolve; }));
    const saveDraft = vi.fn(async () => {
      throw new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, newerDraft);
    });
    const controller = createMethodEditorController(draft.methodId, {
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn().mockResolvedValueOnce(draft).mockResolvedValueOnce(newerDraft),
      publish, saveDraft, create: vi.fn(), list: vi.fn(), validate: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    await controller.load();
    expect(await controller.publish()).toBeNull();
    const replay = controller.publish();
    controller.setField('startWavelengthInput', '710');
    resolveReplay(revision);
    expect(await replay).toEqual(revision);
    expect(publish.mock.calls[0]).toEqual([draft.methodId, 1, expect.any(String)]);
    expect(publish.mock.calls[1]).toEqual(publish.mock.calls[0]);
    expect(controller.store.getState().detail?.draftVersion).toBe(1);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(await controller.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledWith(draft.methodId, expect.objectContaining({ expectedDraftVersion: 1 }));
  });

  it('tracks dirty state, invalidates validation on edit, and prevents duplicate concurrent submissions', async () => {
    const detail = makeMethodDetail();
    let resolveSave!: (value: ScanMethodDetail) => void;
    const saveDraft = vi.fn(() => new Promise<ScanMethodDetail>((resolve) => {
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
      parameters: detail.configuration.acquisition,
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
      configuration: scanConfiguration({ ...detail.configuration.acquisition, startWavelengthNm: 700 }),
    }));
    expect(await p1).toBe(true);
    expect(await p2).toBe(false);
    expect(controller.session.closeState()).toBe('clean');
    expect(onMetaChange).toHaveBeenLastCalledWith({ title: '标准吸光度扫描', dirty: false });
  });

  it('preserves newer edits made after submit when a late save succeeds', async () => {
    const detail = makeMethodDetail();
    let resolveSave!: (value: ScanMethodDetail) => void;
    const saveDraft = vi.fn(() => new Promise<ScanMethodDetail>((resolve) => {
      resolveSave = resolve;
    }));
    const api: MethodApiClient = {
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(),
      create: vi.fn(),
      getMethod: vi.fn(async () => detail),
      saveDraft,
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    };
    const controller = createMethodEditorController('method-1', api);
    await controller.load();

    controller.setField('startWavelengthInput', '700');
    const savePromise = controller.saveDraft();
    expect(saveDraft).toHaveBeenCalledWith('method-1', expect.objectContaining({
      expectedDraftVersion: 1,
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 700 }) }),
    }));

    // User continues editing while save is in flight.
    controller.setField('startWavelengthInput', '760');

    resolveSave(makeMethodDetail({
      draftVersion: 2,
      configuration: scanConfiguration({ ...detail.configuration.acquisition, startWavelengthNm: 700 }),
    }));

    expect(await savePromise).toBe(true);
    expect(controller.store.getState().detail?.draftVersion).toBe(2);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('760');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('captures 409 conflict snapshot on save or publish and supports dismiss, reload, and save-as-new-draft', async () => {
    const localBase = makeMethodDetail({ draftVersion: 1, methodType: 'Scan' });
    const serverLatest = makeMethodDetail({
      draftVersion: 2,
      name: '服务端已更新名称',
      methodType: localBase.methodType,
      configuration: scanConfiguration({ ...localBase.configuration.acquisition, endWavelengthNm: 350 }),
    });
    const createdNew = makeMethodDetail({
      methodId: 'method-2',
      methodCode: 'M-002',
      name: '本地修改名称（副本）',
      methodType: localBase.methodType,
      draftVersion: 1,
      configuration: scanConfiguration({ ...localBase.configuration.acquisition, startWavelengthNm: 720 }),
    });

    const api: MethodApiClient = {
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(),
      create: vi.fn(async () => createdNew),
      getMethod: vi.fn()
        .mockResolvedValueOnce(localBase)
        .mockResolvedValueOnce(serverLatest),
      saveDraft: vi.fn(async () => {
        throw new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, serverLatest);
      }),
      validate: vi.fn(),
      publish: vi.fn(async () => {
        throw new MethodCommandError(409, 'MethodDraftVersionConflict', '发布冲突', [], 2, serverLatest);
      }),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    };

    const controller = createMethodEditorController('method-1', api);
    await controller.load();

    controller.setField('name', '本地修改名称');
    controller.setField('startWavelengthInput', '720');

    expect(await controller.saveDraft()).toBe(false);
    const conflictState = controller.store.getState();
    expect(conflictState.conflict).toMatchObject({
      operation: 'save',
      methodId: 'method-1',
      submittedDraftVersion: 1,
      localBase: expect.objectContaining({ draftVersion: 1 }),
      serverDraft: expect.objectContaining({ draftVersion: 2, name: '服务端已更新名称' }),
    });
    expect(conflictState.conflictDialogOpen).toBe(true);
    expect(conflictState.fields.startWavelengthInput).toBe('720');
    expect(controller.session.closeState()).toBe('dirty');

    // Dismiss preserves working copy and dirty state.
    controller.dismissConflictDialog();
    expect(controller.store.getState().conflictDialogOpen).toBe(false);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('720');
    expect(controller.session.closeState()).toBe('dirty');

    // Reopen conflict dialog and save as new draft.
    controller.reopenConflictDialog();
    expect(controller.store.getState().conflictDialogOpen).toBe(true);

    const savedAsNew = await controller.saveAsNewDraft();
    expect(savedAsNew?.methodCode).toBe('M-002');
    expect(api.create).toHaveBeenCalledWith({
      name: '本地修改名称（副本）',
      description: '初始说明',
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 720 }) }),
      requestId: expect.any(String),
    });
    expect(controller.store.getState().conflict).toBeNull();
    expect(controller.store.getState().detail?.draftVersion).toBe(2);
    expect(controller.session.closeState()).toBe('clean');

    // Reload from server also resets dirty state and conflict.
    controller.setField('startWavelengthInput', '810');
    expect(await controller.saveDraft()).toBe(false);
    expect(controller.store.getState().conflictDialogOpen).toBe(true);
    expect(await controller.reloadFromServer()).toBe(true);
    expect(controller.store.getState().conflict).toBeNull();
    expect(controller.store.getState().conflictDialogOpen).toBe(false);
    expect(controller.store.getState().fields.endWavelengthInput).toBe('350');
    expect(controller.session.closeState()).toBe('clean');
  });
});
