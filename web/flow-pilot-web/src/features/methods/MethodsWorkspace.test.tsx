import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { Workbench } from '../../app/Workbench';
import type { FlowPilotApiClient } from '../measurement/acquisitionApi';
import type { AcquisitionRealtimeClient } from '../measurement/acquisitionRealtime';
import type { SystemStatusResponse } from '../measurement/recoveryTypes';
import type {
  Lambda35PeakCapabilities,
  MethodApiClient,
  MethodValidationResult,
  MpWavelengthScanParameters,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
  WavelengthScanMethodSummary,
} from './methodApi';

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
    { code: 8, speedNmPerMin: 960, minIntervalNm: 0.4, maxIntervalNm: 10, label: '8 · 960 nm/min' },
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

function createFakeMethodServer(initialMethods: WavelengthScanMethodDetail[] = []): {
  api: MethodApiClient;
  revisions: Map<string, WavelengthScanMethodRevision>;
} {
  const methods = new Map<string, WavelengthScanMethodDetail>();
  const revisions = new Map<string, WavelengthScanMethodRevision>();
  let seq = initialMethods.length;
  for (const item of initialMethods) {
    methods.set(item.methodId, item);
  }

  const toSummary = (m: WavelengthScanMethodDetail): WavelengthScanMethodSummary => ({
    methodId: m.methodId,
    methodCode: m.methodCode,
    name: m.name,
    description: m.description,
    acquisitionType: m.acquisitionType,
    draftVersion: m.draftVersion,
    latestPublishedRevisionNumber: m.latestPublishedRevision?.revisionNumber ?? null,
    latestPublishedRevisionId: m.latestPublishedRevision?.revisionId ?? null,
    latestPublishedAtUtc: m.latestPublishedRevision?.publishedAtUtc ?? null,
    hasUnpublishedChanges: m.hasUnpublishedChanges,
    updatedAtUtc: m.updatedAtUtc,
  });

  const validateParams = (
    name: string,
    params: MpWavelengthScanParameters,
  ): MethodValidationResult => {
    const issues = [];
    if (!name.trim()) {
      issues.push({ field: 'name', code: 'InvalidMethodName', message: '方法名称不能为空。' });
    }
    const speed = capabilitiesFixture.speeds.find((s) => s.code === params.scanSpeedCode);
    if (speed && params.intervalNm < speed.minIntervalNm) {
      issues.push({
        field: 'intervalNm',
        code: 'IntervalSpeedMismatch',
        message: `在 ${speed.speedNmPerMin} nm/min 速度下，采点间隔必须为 ${speed.minIntervalNm} 至 ${speed.maxIntervalNm} nm。`,
      });
    }
    const effectiveLampSwitchWavelengthNm = params.uvLampEnabled && params.visibleLampEnabled
      ? params.lampSwitchWavelengthNm
      : null;
    return {
      isValid: issues.length === 0,
      expectedPointCount: Math.floor(Math.abs(params.endWavelengthNm - params.startWavelengthNm) / params.intervalNm) + 1,
      effectiveLampSwitchWavelengthNm,
      issues,
    };
  };

  const api: MethodApiClient = {
    getCapabilities: vi.fn(async () => capabilitiesFixture),
    list: vi.fn(async (query?: string) => {
      const all = [...methods.values()].map(toSummary);
      const q = query?.trim().toLowerCase();
      if (!q) return all;
      return all.filter((m) => m.name.toLowerCase().includes(q) || m.methodCode.toLowerCase().includes(q));
    }),
    create: vi.fn(async (payload) => {
      seq += 1;
      const id = `method-${seq}`;
      const detail: WavelengthScanMethodDetail = {
        methodId: id,
        methodCode: `M-${String(seq).padStart(3, '0')}`,
        name: payload?.name ?? '新建波长扫描方法',
        description: payload?.description ?? null,
        acquisitionType: 'MpWavelengthScan',
        draftVersion: 1,
        draftParameters: payload?.parameters ?? {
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
      };
      methods.set(id, detail);
      return detail;
    }),
    getMethod: vi.fn(async (methodId) => {
      const m = methods.get(methodId);
      if (!m) throw new Error(`Missing method ${methodId}`);
      return structuredClone(m);
    }),
    saveDraft: vi.fn(async (methodId, payload) => {
      const existing = methods.get(methodId)!;
      const updated: WavelengthScanMethodDetail = {
        ...existing,
        name: payload.name,
        description: payload.description ?? null,
        draftVersion: existing.draftVersion + 1,
        draftParameters: payload.parameters,
        effectiveLampSwitchWavelengthNm: payload.parameters.uvLampEnabled && payload.parameters.visibleLampEnabled
          ? payload.parameters.lampSwitchWavelengthNm
          : null,
        hasUnpublishedChanges: true,
        updatedAtUtc: '2026-12-07T08:05:00Z',
      };
      methods.set(methodId, updated);
      return structuredClone(updated);
    }),
    validate: vi.fn(async (_methodId, payload) => validateParams(payload.name, payload.parameters)),
    publish: vi.fn(async (methodId, expectedDraftVersion) => {
      const existing = methods.get(methodId)!;
      const validation = validateParams(existing.name, existing.draftParameters);
      const revNum = existing.revisions.length + 1;
      const rev: WavelengthScanMethodRevision = {
        revisionId: `rev-${methodId}-${revNum}`,
        methodId,
        methodCode: existing.methodCode,
        methodName: existing.name,
        methodDescription: existing.description,
        acquisitionType: existing.acquisitionType,
        revisionNumber: revNum,
        draftVersion: expectedDraftVersion,
        parameters: structuredClone(existing.draftParameters),
        effectiveLampSwitchWavelengthNm: validation.effectiveLampSwitchWavelengthNm,
        expectedPointCount: validation.expectedPointCount ?? 201,
        scanSpeedNmPerMin: capabilitiesFixture.speeds.find((s) => s.code === existing.draftParameters.scanSpeedCode)?.speedNmPerMin ?? 480,
        resultUnit: existing.draftParameters.measurementMode === 'Absorbance' ? 'A' : '%T',
        semanticDigest: `digest-${revNum}`,
        publishedAtUtc: `2026-12-07T08:1${revNum}:00Z`,
      };
      revisions.set(rev.revisionId, rev);
      const summary = {
        revisionId: rev.revisionId,
        methodId: rev.methodId,
        methodCode: rev.methodCode,
        methodName: rev.methodName,
        acquisitionType: rev.acquisitionType,
        revisionNumber: rev.revisionNumber,
        draftVersion: rev.draftVersion,
        parameters: rev.parameters,
        effectiveLampSwitchWavelengthNm: rev.effectiveLampSwitchWavelengthNm,
        expectedPointCount: rev.expectedPointCount,
        scanSpeedNmPerMin: capabilitiesFixture.speeds.find((s) => s.code === rev.parameters.scanSpeedCode)?.speedNmPerMin ?? 480,
        resultUnit: rev.parameters.measurementMode === 'Absorbance' ? 'A' : '%T',
        publishedAtUtc: rev.publishedAtUtc,
      };
      methods.set(methodId, {
        ...existing,
        hasUnpublishedChanges: false,
        latestPublishedRevision: summary,
        revisions: [summary, ...existing.revisions],
      });
      return structuredClone(rev);
    }),
    listRevisions: vi.fn(async () => []),
    getRevision: vi.fn(async (revisionId) => structuredClone(revisions.get(revisionId)!)),
  };

  return { api, revisions };
}

function createStubAcquisitionClients(): { apiClient: FlowPilotApiClient; realtimeClient: AcquisitionRealtimeClient } {
  const status: SystemStatusResponse = {
    instrumentId: 'inst-phoenix-1',
    canAcceptNewWork: false,
    serverPermit: {
      canAcceptNewWork: false,
      persistenceConfigured: true,
      gateState: 'Closed',
      gateReason: 'Instrument offline',
      isStartupReconciled: true,
      isCommunicationHealthy: false,
      requiresOperatorConfirmation: false,
      hasUnknownOperation: false,
      authorityEpoch: 1,
      runtimeVersion: 1,
      activeOperationId: null,
      canSubmitConfirmation: false,
      pendingConfirmationOperations: [],
      latestConfirmation: null,
    },
    deviceHostReadiness: {
      deviceHostId: 'host-1',
      hostSessionId: 'hs-1',
      hostGeneration: 1,
      connectionSessionId: 'cs-1',
      connectionGeneration: 1,
      accessGeneration: 1,
      controlStreamConnected: false,
      spectrumStreamConnected: false,
      controlConnectionId: null,
      spectrumConnectionId: null,
      instrumentLinkState: 'DISCONNECTED',
      instrumentState: 'Unknown',
      instrumentErrorCode: 0,
      hardwareIdentity: null,
      canExecuteNewScan: false,
      pendingSpoolChunks: 0,
      activeOperationId: null,
      blockingReasons: [],
    },
  };
  const apiClient: FlowPilotApiClient = {
    getSystemStatus: vi.fn(async () => status),
    listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
    getAcquisition: vi.fn(),
    getSpectrum: vi.fn(),
    getArtifactInfo: vi.fn(),
    startAcquisition: vi.fn(),
    stopAcquisition: vi.fn(),
    confirmRecovery: vi.fn(),
    rebuildInstrumentSession: vi.fn(),
  };
  const realtimeClient: AcquisitionRealtimeClient = {
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    subscribeInstrument: vi.fn(async () => undefined),
    unsubscribeInstrument: vi.fn(async () => undefined),
    subscribeAcquisition: vi.fn(async () => undefined),
    unsubscribeAcquisition: vi.fn(async () => undefined),
    onAcquisitionUpdated: () => () => undefined,
    onSpectrumChunkStaged: () => () => undefined,
    onSystemStatusChanged: () => () => undefined,
    onReconnecting: () => () => undefined,
    onReconnected: () => () => undefined,
    onClose: () => () => undefined,
  };
  return { apiClient, realtimeClient };
}

describe('Method Library and Editor Workspaces', () => {
  it('handles library error+retry, empty state, search by name or code, and no-match state', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    let failFirstList = true;
    const baseList = api.list;
    api.list = vi.fn(async (query?: string) => {
      if (failFirstList) {
        failFirstList = false;
        throw new Error('Network unavailable');
      }
      return baseList(query);
    });

    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));

    // Load error with retry
    expect(await screen.findByText(/加载方法库失败/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '重试' }));

    // Empty library
    expect(await screen.findByText(/方法库暂无方法/)).toBeInTheDocument();

    // Create two methods
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    await screen.findByRole('textbox', { name: '方法名称' });

    // Switch back to Method Library tab and create second method
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    await user.click(screen.getByRole('button', { name: '新建方法' }));

    // Search by code and no-match
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    const libraryPanel = () => screen.getByRole('tabpanel');
    const search = within(libraryPanel()).getByRole('textbox', { name: '搜索方法' });
    await user.type(search, 'M-002');
    await waitFor(() => {
      const table = within(libraryPanel()).getByRole('table', { name: '方法库列表' });
      expect(within(table).getByText('M-002')).toBeInTheDocument();
      expect(within(table).queryByText('M-001')).not.toBeInTheDocument();
    });

    await user.clear(search);
    await user.type(search, '不存在的方法');
    expect(await within(libraryPanel()).findByText(/未找到匹配的方法/)).toBeInTheDocument();
  }, 15_000);

  it('keeps two independent method sessions, deduplicates tab open, validates with invalidation and single-lamp notice', async () => {
    const user = userEvent.setup();
    const m1: WavelengthScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
      description: '说明甲',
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
    };
    const m2: WavelengthScanMethodDetail = {
      ...m1,
      methodId: 'm2',
      methodCode: 'M-002',
      name: '方法乙',
      description: '说明乙',
    };

    const { api } = createFakeMethodServer([m1, m2]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const tabs = within(screen.getByRole('tablist', { name: '工作台文档' }));
    const activePanel = () => screen.getByRole('tabpanel');

    // Open Method 1 and edit start wavelength
    await user.click(await within(activePanel()).findByRole('button', { name: '打开 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '750' } });

    // Open Method 2 -> independent draft
    await user.click(tabs.getByRole('tab', { name: '方法库' }));
    await user.click(within(activePanel()).getByRole('button', { name: '打开 方法乙' }));
    await within(activePanel()).findByDisplayValue('方法乙');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('600');

    // Re-opening Method 1 from library deduplicates tab and preserves unsaved edit 750
    await user.click(tabs.getByRole('tab', { name: '方法库' }));
    await user.click(within(activePanel()).getByRole('button', { name: '打开 方法甲' }));
    expect(tabs.getAllByRole('tab').filter((t) => t.textContent === '方法甲')).toHaveLength(1);
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('750');

    // Speed-interval mismatch -> validate -> field error; then edit invalidates validation
    fireEvent.change(within(activePanel()).getByRole('combobox', { name: '扫描速度 (nm/min)' }), { target: { value: '8' } });
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '采点间隔 (nm)' }), { target: { value: '0.2' } });
    await user.click(within(activePanel()).getByRole('button', { name: '校验' }));
    const intervalField = within(activePanel()).getByRole('textbox', { name: '采点间隔 (nm)' });
    await waitFor(() => {
      expect(intervalField).toHaveAttribute('aria-invalid', 'true');
      expect(intervalField).toHaveAccessibleDescription(/960 nm\/min/);
    });
    expect(within(activePanel()).getByText(/实际设备准备：/)).toBeInTheDocument();

    fireEvent.change(intervalField, { target: { value: '0.5' } });
    await waitFor(() => expect(intervalField).toHaveAttribute('aria-invalid', 'false'));

    // Single-lamp mode clears switch point and shows inactive message
    await user.click(within(activePanel()).getByRole('checkbox', { name: 'UV 灯（氘灯）' }));
    expect(within(activePanel()).getByText(/单灯模式下当前不生效/)).toBeInTheDocument();
  }, 20_000);

  it('publishes V1 and V2 explicitly and opens immutable V1 from version history', async () => {
    const user = userEvent.setup();
    const m1: WavelengthScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
      description: '说明甲',
      acquisitionType: 'MpWavelengthScan',
      draftVersion: 1,
      draftParameters: {
        startWavelengthNm: 750,
        endWavelengthNm: 400,
        intervalNm: 0.5,
        scanSpeedCode: 8,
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
    };

    const { api } = createFakeMethodServer([m1]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const activePanel = () => screen.getByRole('tabpanel');

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');

    // Explicit publish V1
    await user.click(within(activePanel()).getByRole('button', { name: '发布' }));
    const dialog1 = await screen.findByRole('dialog', { name: '确认发布方法修订' });
    await user.click(within(dialog1).getByRole('button', { name: '确认发布' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(activePanel()).findByText(/已发布版本 V1/);

    // Edit to single-lamp mode + 700 nm -> save -> publish V2
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    await user.click(within(activePanel()).getByRole('checkbox', { name: 'UV 灯（氘灯）' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '700' } });
    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    await within(activePanel()).findByText(/草稿已保存/);
    await user.click(within(activePanel()).getByRole('button', { name: '发布' }));
    const dialog2 = await screen.findByRole('dialog', { name: '确认发布方法修订' });
    await user.click(within(dialog2).getByRole('button', { name: '确认发布' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(activePanel()).findByText(/已发布版本 V2/);

    // Open V1 from Version History -> read-only tab shows frozen V1 parameters (750 nm)
    await user.click(within(activePanel()).getByRole('button', { name: '版本历史' }));
    await user.click(within(activePanel()).getByRole('button', { name: '查看 V1 只读修订' }));
    expect(await within(activePanel()).findByText(/只读修订/)).toBeInTheDocument();
    expect(within(activePanel()).getByText('750 nm')).toBeInTheDocument();
  }, 20_000);
});
