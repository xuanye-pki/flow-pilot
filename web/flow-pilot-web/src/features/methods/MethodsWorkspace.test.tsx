import { mockPagedMethodLibrary } from './methodLibraryTestFixture';
import { defaultScanningQuant } from './scanningQuantDraft';
import { scanConfiguration, type ScanMethodDetail } from './methodEditorStore';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { Workbench } from '../../app/Workbench';
import type { FlowPilotApiClient } from '../measurement/acquisitionApi';
import type { AcquisitionRealtimeClient } from '../measurement/acquisitionRealtime';
import type { SystemStatusResponse } from '../measurement/recoveryTypes';
import {
  MethodCommandError,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type MethodValidationResult,
  type MpWavelengthScanParameters,
  type ScanConfiguration,
  type WavelengthScanMethodRevision,
  type WavelengthScanMethodSummary,
} from './methodApi';

function requireScan(configuration: ScanMethodDetail['configuration'] | Record<string, unknown>): ScanConfiguration {
  if (configuration.methodType !== 'Scan') throw new Error('Expected the Scan test fixture.');
  return configuration as ScanConfiguration;
}

const capabilitiesFixture: Lambda35PeakCapabilities = {
  targetModel: 'Lambda 35 Peak',
  linearCellChangerSlotCounts: [8],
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
    { value: 'PercentTransmittance', label: '透射率 (%T)', unit: '%T', enabled: true },
  ],
};

function createFakeMethodServer(initialMethods: ScanMethodDetail[] = []): {
  api: MethodApiClient;
  methods: Map<string, ScanMethodDetail>;
  revisions: Map<string, WavelengthScanMethodRevision>;
} {
  const methods = new Map<string, ScanMethodDetail>();
  const revisions = new Map<string, WavelengthScanMethodRevision>();
  let seq = initialMethods.length;
  for (const item of initialMethods) {
    methods.set(item.methodId, item);
  }

  const toSummary = (m: ScanMethodDetail): WavelengthScanMethodSummary => ({
    methodId: m.methodId,
    methodCode: m.methodCode,
    name: m.name,
    description: m.description,
    acquisitionType: m.acquisitionType,
    methodType: m.methodType,
    draftVersion: m.draftVersion,
    latestPublishedRevisionNumber: m.latestPublishedRevision?.revisionNumber ?? null,
    latestPublishedRevisionId: m.latestPublishedRevision?.revisionId ?? null,
    latestPublishedAtUtc: m.latestPublishedRevision?.publishedAtUtc ?? null,
    hasUnpublishedChanges: m.hasUnpublishedChanges,
    updatedAtUtc: m.updatedAtUtc,
    folderId: m.folderId,
  });

  const validateParams = (
    name: string,
    params: MpWavelengthScanParameters,
  ): MethodValidationResult => {
    const issues = [];
    if (!name.trim()) {
      issues.push({ severity: 'error', field: 'name', code: 'InvalidMethodName', message: '方法名称不能为空。' });
    }
    const speed = capabilitiesFixture.speeds.find((s) => s.code === params.scanSpeedCode);
    if (speed && params.intervalNm < speed.minIntervalNm) {
      issues.push({
        severity: 'error',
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
      const detail: ScanMethodDetail = {
        methodId: id,
        methodCode: `M-${String(seq).padStart(3, '0')}`,
        name: payload?.name ?? '新建波长扫描方法',
        description: payload?.description ?? null,
        acquisitionType: 'MpWavelengthScan',
        methodType: payload.configuration.methodType,
        folderId: payload?.folderId,
        draftVersion: 1,
        configuration: requireScan(payload.configuration),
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
      if (existing.draftVersion !== payload.expectedDraftVersion) {
        throw new MethodCommandError(
          409,
          'MethodDraftVersionConflict',
          `草稿版本已过期（服务器当前草稿版本 ${existing.draftVersion}）。当前编辑已保留，请先核对服务器版本或重新打开后再操作。`,
          [],
          existing.draftVersion,
          structuredClone(existing),
        );
      }
      const updated: ScanMethodDetail = {
        ...existing,
        name: payload.name,
        description: payload.description ?? null,
        draftVersion: existing.draftVersion + 1,
        configuration: requireScan(payload.configuration),
        effectiveLampSwitchWavelengthNm: requireScan(payload.configuration).acquisition!.uvLampEnabled && requireScan(payload.configuration).acquisition!.visibleLampEnabled
          ? requireScan(payload.configuration).acquisition!.lampSwitchWavelengthNm
          : null,
        hasUnpublishedChanges: true,
        updatedAtUtc: '2026-12-07T08:05:00Z',
      };
      methods.set(methodId, updated);
      return structuredClone(updated);
    }),
    validate: vi.fn(async (_methodId, payload) => validateParams(payload.name, requireScan(payload.configuration).acquisition!)),
    publish: vi.fn(async (methodId, expectedDraftVersion) => {
      const existing = methods.get(methodId)!;
      if (existing.draftVersion !== expectedDraftVersion) {
        throw new MethodCommandError(
          409,
          'MethodDraftVersionConflict',
          `草稿版本已过期（服务器当前草稿版本 ${existing.draftVersion}）。当前编辑已保留，请先核对服务器版本或重新打开后再操作。`,
          [],
          existing.draftVersion,
          structuredClone(existing),
        );
      }
      const validation = validateParams(existing.name, existing.configuration.acquisition!);
      const revNum = existing.revisions.length + 1;
      const rev: WavelengthScanMethodRevision = {
        revisionId: `rev-${methodId}-${revNum}`,
        methodId,
        methodCode: existing.methodCode,
        methodName: existing.name,
        methodDescription: existing.description,
        acquisitionType: 'MpWavelengthScan',
        methodType: existing.methodType,
        revisionNumber: revNum,
        draftVersion: expectedDraftVersion,
        parameters: structuredClone(existing.configuration.acquisition!),
        effectiveLampSwitchWavelengthNm: validation.effectiveLampSwitchWavelengthNm,
        expectedPointCount: validation.expectedPointCount ?? 201,
        scanSpeedNmPerMin: 987.5,
        resultUnit: existing.configuration.acquisition!.measurementMode === 'Absorbance' ? 'A' : '%T',
        semanticDigest: `digest-${revNum}`,
        publication: {
          configuration: structuredClone(existing.configuration),
          scanSpeedNmPerMin: 987.5,
          resultUnit: 'A',
          capabilityVersion: 'fixture-frozen-capabilities',
          validationVersion: 'fixture-frozen-validation',
          processingAlgorithmVersion: null,
          resourceReferences: [],
          publishedBy: 'fixture-operator',
        },
        publishedAtUtc: `2026-12-07T08:1${revNum}:00Z`,
      };
      revisions.set(rev.revisionId, rev);
      const summary = {
        revisionId: rev.revisionId,
        methodId: rev.methodId,
        methodCode: rev.methodCode,
        methodName: rev.methodName,
        acquisitionType: rev.acquisitionType,
        methodType: rev.methodType,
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

  mockPagedMethodLibrary(api, row => methods.get(row.methodId)?.configuration.instrumentModel ?? 'Lambda 35 Peak');
  return { api, methods, revisions };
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
  it('shows why report output is unavailable without editing or writing the method draft', async () => {
    const user = userEvent.setup();
    const { api, methods } = createFakeMethodServer();
    const name = 'Output availability QA';
    const saved = await api.create({
      requestId: crypto.randomUUID(), name,
      configuration: scanConfiguration({
        startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
        measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
        visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
      }),
    });
    vi.mocked(api.create).mockClear();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 ' + name }));
    const editor = within(await screen.findByRole('tabpanel', { name }));
    const nav = within(editor.getByRole('navigation', { name: '方法配置分区' }));
    const section = nav.getByRole('button', { name: /^输出与选项$/u });
    await user.click(section);
    expect(section).toHaveAttribute('aria-current', 'true');

    const output = within(editor.getByRole('region', { name: '报告与归档' }));
    expect(output.getByRole('status')).toHaveTextContent(/报告模板目录和交付服务尚未接入/u);
    expect(output.getByText(/报告模板版本、打印或导出频率、打印到数据库/u)).toBeVisible();
    expect(output.getByText(/保存方法草稿不会生成或交付报告/u)).toBeVisible();
    for (const role of ['combobox', 'checkbox', 'button', 'textbox']) {
      expect(output.queryByRole(role)).not.toBeInTheDocument();
    }

    expect(editor.getByRole('button', { name: '保存草稿' })).toBeDisabled();
    expect(editor.getByRole('button', { name: '撤销' })).toBeDisabled();
    await user.click(nav.getByRole('button', { name: '样品信息' }));
    expect(editor.queryByRole('region', { name: '报告与归档' })).not.toBeInTheDocument();
    await user.click(section);
    expect(editor.getByRole('region', { name: '报告与归档' })).toBeVisible();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(methods.get(saved.methodId)).toEqual(saved);
  });

  it('opens Scan baseline settings from navigation or an issue and clears both switches in energy mode as one edit', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '新建方法' }));
    const create = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.clear(create.getByRole('textbox', { name: '方法名称' }));
    await user.type(create.getByRole('textbox', { name: '方法名称' }), '基线设置草稿');
    await user.click(create.getByRole('button', { name: '创建并打开编辑器' }));
    const editor = within(await screen.findByRole('tabpanel', { name: /基线设置草稿/u }));
    const button = (name: string) => editor.getByRole('button', { name });
    const full = () => editor.getByRole('checkbox', { name: '100%T / 0A 基线' });
    const dark = () => editor.getByRole('checkbox', { name: '0%T 暗基线' });
    await user.click(button('采集'));
    expect(editor.queryByRole('checkbox', { name: '0%T 暗基线' })).not.toBeInTheDocument();

    vi.mocked(api.validate).mockResolvedValue({
      isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [{ field: 'use0Baseline', severity: 'error', code: 'InvalidDarkBaseline', message: '检查暗基线设置。' }],
    });
    await user.click(button('校验'));
    await user.click(await editor.findByRole('button', { name: '检查暗基线设置。' }));
    expect(button('基线校正')).toHaveAttribute('aria-current', 'true');
    expect(button('基线校正')).toHaveAccessibleDescription('1 项问题');
    expect(dark()).toHaveFocus();
    expect(editor.getByText(/校正资源尚未接入/u)).toBeVisible();

    await user.click(full());
    await user.click(dark());
    expect(full()).toBeChecked();
    expect(dark()).toBeChecked();
    await user.click(button('采集'));
    await user.click(editor.getByRole('combobox', { name: '测量模式' }));
    await user.click(await screen.findByRole('option', { name: 'E2' }));
    expect(editor.getByText(/能量（E2），不使用基线校正/u)).toBeVisible();
    await user.click(button('基线校正'));
    expect(full()).toBeDisabled();
    expect(dark()).toBeDisabled();
    expect(full()).not.toBeChecked();
    expect(dark()).not.toBeChecked();
    expect(editor.getByText(/能量（E2），不使用基线校正/u)).toBeVisible();
    await user.click(button('撤销'));
    expect(full()).toBeEnabled();
    expect(dark()).toBeEnabled();
    expect(full()).toBeChecked();
    expect(dark()).toBeChecked();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(button('保存草稿'));
    const saved = vi.mocked(api.create).mock.calls[0]?.[0].configuration;
    expect(saved).toMatchObject({ use100Baseline: true, use0Baseline: true });
  }, 20_000);

  it('appends one grouped draft row and keeps one Undo/Redo without writing until Save Draft', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '样品组草稿');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));
    const panel = await screen.findByRole('tabpanel', { name: /样品组草稿/u });
    const editor = within(panel);
    await user.click(editor.getByRole('button', { name: '样品信息' }));
    const command = (name: string) => editor.getByRole('button', { name });
    const rows = () => Array.from(panel.querySelectorAll('[role="row"][row-id]'), row => row.getAttribute('row-id'));
    const append = () => command('新增组内样品行');
    expect(append()).toBeDisabled();
    await user.click(command('新增样品行'));
    await waitFor(() => expect(rows()).toHaveLength(1));
    const original = rows();
    await user.click(append());
    await waitFor(() => expect(rows()).toHaveLength(2));
    const expanded = rows();
    expect(expanded[0]).toBe(original[0]);
    expect(expanded[1]).not.toBe(original[0]);
    expect(editor.getByRole('spinbutton', { name: '样品组数量' })).toHaveValue(1);
    await user.click(command('撤销'));
    await waitFor(() => expect(rows()).toEqual(original));
    expect(append()).toBeDisabled();
    await user.click(command('重做'));
    await waitFor(() => expect(rows()).toEqual(expanded));
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(command('保存草稿'));
    await waitFor(() => expect(api.create).toHaveBeenCalledTimes(1));
    const saved = vi.mocked(api.create).mock.calls[0]?.[0].configuration.sampleTemplate?.rows;
    expect(saved?.map(row => row.id)).toEqual(expanded);
    expect(saved?.[1]).toMatchObject({ groupId: original[0], type: 'Sample', values: {} });
  }, 20000);

  it('keeps sample table and valid per-method selection beside one dock, and locates the same exact issue twice', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    vi.mocked(api.validate).mockResolvedValue({
      isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [{ field: 'configuration.sampleTemplate.rows[0].sampleId', severity: 'error',
        code: 'InvalidSampleName', message: '请检查第一个样品的名称。' }],
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const open = async (name: string) => {
      await user.click(screen.getByRole('button', { name: '打开 方法库' }));
      await user.click(await screen.findByRole('button', { name: '新建方法' }));
      const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
      await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
      await user.type(dialog.getByRole('textbox', { name: '方法名称' }), name);
      await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));
      const editor = within(await screen.findByRole('tabpanel', { name: new RegExp(name, 'u') }));
      await user.click(editor.getByRole('button', { name: '样品信息' }));
      return editor;
    };
    const editor = await open('Dock Alpha');
    const dock = within(editor.getByRole('complementary', { name: '方法检查器' }));
    expect(editor.queryByRole('complementary', { name: '样品检查器' })).not.toBeInTheDocument();
    const issues = () => dock.getByRole('tab', { name: /^问题/u });
    const inspect = () => dock.getByRole('tab', { name: '检查器' });
    const sampleName = () => dock.getByRole('textbox', { name: '样品名称' });
    const preview = () => dock.getByRole('tab', { name: '预览' });
    expect(preview()).toHaveAttribute('aria-selected', 'true');
    expect(within(dock.getByRole('tabpanel', { name: '预览' })).getByText('600 nm → 400 nm')).toBeVisible();
    expect(dock.queryByRole('textbox', { name: '样品名称' })).not.toBeInTheDocument();
    expect(api.validate).not.toHaveBeenCalled();

    await user.click(inspect());
    expect(dock.getByText('选中样品或列标题查看详情。')).toBeVisible();
    await user.click(editor.getByRole('button', { name: '样品信息' }));
    expect(inspect()).toHaveAttribute('aria-selected', 'true');
    await user.click(editor.getByRole('button', { name: '常规' }));
    expect(dock.queryByRole('tab', { name: '预览' })).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: '样品信息' }));
    expect(preview()).toHaveAttribute('aria-selected', 'true');

    await user.click(editor.getByRole('button', { name: '新增样品行' }));
    expect(dock.queryByRole('textbox', { name: '样品名称' })).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: '检查器' }));
    expect(inspect()).toHaveAttribute('aria-selected', 'true');
    fireEvent.change(sampleName(), { target: { value: 'Alpha first' } });
    await user.click(editor.getByRole('button', { name: '新增样品行' }));
    fireEvent.change(sampleName(), { target: { value: 'Alpha second' } });

    await user.click(editor.getByRole('button', { name: '校验' }));
    inspect().focus();
    await user.keyboard('{ArrowRight}{Enter}');
    expect(issues()).toHaveAttribute('aria-selected', 'true');
    expect(dock.queryByRole('textbox', { name: '样品名称' })).not.toBeInTheDocument();
    const issue = () => dock.getByRole('button', { name: '请检查第一个样品的名称。' });
    for (const key of ['{Enter}', ' ']) {
      issue().focus();
      await user.keyboard(key);
      expect(sampleName()).toHaveFocus();
      expect(sampleName()).toHaveValue('Alpha first');
      await user.click(issues());
    }
    await user.click(inspect());
    expect(sampleName()).toHaveValue('Alpha first');

    const other = await open('Dock Beta');
    const otherDock = within(other.getByRole('complementary', { name: '方法检查器' }));
    await user.click(other.getByRole('button', { name: '检查器' }));
    expect(otherDock.getByText('选中样品或列标题查看详情。')).toBeVisible();
    expect(otherDock.queryByRole('textbox', { name: '样品名称' })).not.toBeInTheDocument();
    const alphaTab = screen.getByRole('tab', { name: /Dock Alpha/u });
    await user.click(alphaTab);
    expect(sampleName()).toHaveValue('Alpha first');
    expect(sampleName()).not.toHaveFocus();

    await user.click(editor.getByRole('button', { name: '新增自定义列' }));
    expect(dock.getByRole('textbox', { name: '列名称' })).toBeVisible();
    expect(dock.queryByRole('textbox', { name: '样品名称' })).not.toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  }, 20000);

  it('previews the current Scanning Quant draft settings in Samples without requesting a spectrum or changing data', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    const name = 'Quant sample preview';
    const listed = await api.create({
      requestId: crypto.randomUUID(), name,
      configuration: scanConfiguration({ startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
        measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true, lampSwitchWavelengthNm: 340 }),
    });
    const draft = defaultScanningQuant('Lambda 365+');
    vi.mocked(api.getMethod).mockResolvedValue({
      ...listed, methodType: 'ScanningQuant', acquisitionType: null,
      configuration: { ...draft, acquisition: { ...draft.acquisition, startWavelengthNm: 200.125, endWavelengthNm: 470.75 } },
      scanningQuantDecimalText: {
        startWavelengthNm: '200.125', endWavelengthNm: '470.75', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255',
      },
    });
    const previewScan = vi.fn<NonNullable<MethodApiClient['previewScan']>>();
    const previewCalibration = vi.fn<NonNullable<MethodApiClient['previewCalibration']>>();
    api.previewScan = previewScan;
    api.previewCalibration = previewCalibration;
    vi.mocked(api.create).mockClear();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 Quant sample preview' }));
    const editor = within(await screen.findByRole('tabpanel', { name }));
    await user.click(editor.getByRole('button', { name: '样品信息' }));
    const dock = within(editor.getByRole('complementary', { name: '方法检查器' }));
    const preview = within(dock.getByRole('tabpanel', { name: '预览' }));
    expect(preview.getByText('200.125 nm')).toBeVisible();
    expect(preview.getByText('470.75 nm')).toBeVisible();
    expect(preview.getByText('分析物：dsDNA (ng/µL)')).toBeVisible();
    expect(preview.queryByRole('img')).not.toBeInTheDocument();
    expect(preview.getByText(/不代表实测数据/)).toBeVisible();

    await user.click(dock.getByRole('tab', { name: '检查器' }));
    expect(dock.getByText('选中样品或列标题查看详情。')).toBeVisible();
    await user.click(dock.getByRole('tab', { name: '预览' }));
    expect(preview.getByText('200.125 nm')).toBeVisible();
    expect(previewScan).not.toHaveBeenCalled();
    expect(previewCalibration).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it('enables the native Sample cell Save affordance without dirtying a clean draft before one click', async () => {
    const user = userEvent.setup();
    const { api, methods } = createFakeMethodServer();
    const row = { id: 'ce89155f-6e21-4e87-9cc9-bdf9af06a9b8', groupId: null,
      sampleId: 'Old sample', type: 'Sample', description: null, concentration: null, factor: '1.0000', comments: null, values: {} };
    const created = await api.create({
      requestId: crypto.randomUUID(), name: 'Inline sample Save',
      configuration: { ...scanConfiguration({ startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
        measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true, lampSwitchWavelengthNm: 340 }),
        sampleTemplate: { columns: [], rows: [row] } },
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 Inline sample Save' }));
    const panel = await screen.findByRole('tabpanel', { name: 'Inline sample Save' });
    const editor = within(panel);
    await user.click(editor.getByRole('button', { name: '样品信息' }));
    const save = () => editor.getByRole('button', { name: '保存草稿' });
    const nativeCell = () => panel.querySelector<HTMLElement>(`[row-id="${row.id}"] [role="gridcell"][col-id="sampleId"]`)!;
    await waitFor(() => expect(nativeCell()).toBeInTheDocument());
    const start = async () => {
      await user.click(nativeCell());
      return await editor.findByRole('textbox', { name: 'Input Editor' });
    };

    expect(save()).toBeDisabled();
    await start();
    await waitFor(() => expect(save()).toBeEnabled());
    expect(editor.queryByText('未保存更改')).not.toBeInTheDocument();
    await user.click(save());
    await waitFor(() => expect(save()).toBeDisabled());
    expect(api.saveDraft).not.toHaveBeenCalled();

    const abandoned = await start();
    await user.clear(abandoned);
    await user.type(abandoned, 'Canceled sample');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(save()).toBeDisabled());
    expect(nativeCell()).toHaveTextContent('Old sample');
    expect(api.saveDraft).not.toHaveBeenCalled();

    const pending = await start();
    await user.clear(pending);
    await user.type(pending, 'Saved from native grid');
    expect(pending).toHaveValue('Saved from native grid');
    expect(editor.queryByText('未保存更改')).not.toBeInTheDocument();
    expect(methods.get(created.methodId)?.configuration.sampleTemplate?.rows[0]?.sampleId).toBe('Old sample');
    await user.click(save());
    await waitFor(() => expect(api.saveDraft).toHaveBeenCalledTimes(1));
    expect(methods.get(created.methodId)?.configuration.sampleTemplate?.rows[0]).toEqual({ ...row, sampleId: 'Saved from native grid' });
    await waitFor(() => expect(save()).toBeDisabled());
  }, 20_000);


  it('shows active temperature first and opens the exact accessory pane from Issues', async () => {
    const user = userEvent.setup();
    const model = 'Lambda 45';
    const referenceAcquisition = { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340 };
    const routine: ScanMethodDetail = {
      methodId: 'compact-routine', methodCode: 'M-001', name: 'Compact Routine', description: null,
      methodType: 'Scan', acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      createdAtUtc: '2026-12-20T01:00:00Z', updatedAtUtc: '2026-12-20T01:00:00Z',
      peltierDecimalText: { targetTemperatureC: '-4' },
      configuration: { methodType: 'Scan', schemaVersion: 1, instrumentModel: model, referenceAcquisition,
        accessories: { peltier: { enabled: true, kind: 'Routine', targetTemperatureC: -4,
          routine: { temperatureControl: true, externalProbe: false } } } },
    };
    const { api } = createFakeMethodServer([routine]);
    api.getReferenceScanProfile = vi.fn(async () => ({
      targetModel: model, defaults: referenceAcquisition, speeds: [], slits: [2],
      minLampSwitchWavelengthNm: 280, maxLampSwitchWavelengthNm: 450, linearCellChangerSlotCounts: [8],
      referenceTemperature: { controllerKind: 'Routine', linkedCellChangerSlotCounts: [] },
    }));
    vi.mocked(api.validate).mockResolvedValue({
      isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [{ field: 'configuration.accessories.peltier.targetTemperatureC', severity: 'error',
        code: 'InvalidPeltier', message: '检查 Routine 目标温度。' }],
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 Compact Routine' }));
    const editor = within(await screen.findByRole('tabpanel', { name: /Compact Routine/u }));
    await user.click(await editor.findByRole('button', { name: '附件' }));
    const menu = within(editor.getByRole('group', { name: '附件配置' }));
    const temperature = () => editor.getByRole('textbox', { name: '目标温度' });
    expect(menu.getByRole('button', { name: 'Routine Peltier' })).toHaveAttribute('aria-pressed', 'true');
    expect(temperature()).toHaveValue('-4');
    expect(editor.queryByRole('switch', { name: '启用 Linear Cell Changer' })).not.toBeInTheDocument();
    fireEvent.change(temperature(), { target: { value: '-3' } });
    await user.click(menu.getByRole('button', { name: '线性池架' }));
    expect(editor.getByText('启用 Linear Cell Changer', { exact: true })).toBeVisible();
    expect(editor.queryByRole('textbox', { name: '目标温度' })).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: '校验' }));
    const issue = await editor.findByRole('button', { name: '检查 Routine 目标温度。' });
    await user.click(issue);
    await waitFor(() => expect(temperature()).toHaveFocus());
    expect(temperature()).toHaveValue('-3');
    await user.click(issue);
    expect(temperature()).toHaveFocus();
    await user.click(editor.getByRole('button', { name: '撤销' }));
    expect(temperature()).toHaveValue('-4');
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  }, 15000);

  it('undoes the holder and remapped physical sample slots together and retains dormant assignments on save', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(within(screen.getByRole('navigation', { name: '工作台活动栏' })).getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '池架方法');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));
    const editor = () => within(screen.getByRole('tabpanel', { name: /池架方法/u }));
    const command = async (name: string) => user.click(await editor().findByRole('button', { name }));

    await command('样品信息');
    await command('新增样品行');
    await command('新增样品行');
    await command('附件');
    expect(editor().queryByRole('button', { name: /Peltier/u })).not.toBeInTheDocument();
    await user.click(editor().getByRole('switch', { name: '启用 Linear Cell Changer' }));
    expect(editor().getByRole('combobox', { name: '池架型号' })).toBeDisabled();
    expect(editor().getByRole('combobox', { name: '池架型号' })).toHaveValue('8+1');
    await user.click(editor().getByRole('button', { name: '槽位 1' }));
    expect(editor().getByRole('button', { name: '槽位 1' })).toHaveAttribute('aria-pressed', 'false');
    await command('撤销');
    expect(editor().getByRole('button', { name: '槽位 1' })).toHaveAttribute('aria-pressed', 'true');
    await command('撤销');
    expect(editor().getByRole('switch', { name: '启用 Linear Cell Changer' })).not.toBeChecked();
    await command('重做');
    await command('重做');
    expect(editor().getByRole('button', { name: '槽位 1' })).toHaveAttribute('aria-pressed', 'false');
    await user.click(editor().getByRole('switch', { name: '启用 Linear Cell Changer' }));
    await command('样品信息');
    await command('保存草稿');
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      configuration: expect.objectContaining({
        accessories: { linearCellChanger: expect.objectContaining({ enabled: false, enabledSlots: [2, 3, 4, 5, 6, 7, 8] }) },
        sampleTemplate: { columns: [], rows: [expect.objectContaining({ cell: 2 }), expect.objectContaining({ cell: 2 })] },
      }),
    }), expect.any(Function)));
  }, 20000);

  it('retains a nested destination across filters and creates it only on first save', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    api.listFolders = vi.fn(async () => [
      { folderId: 'region', parentFolderId: null, name: '区域', libraryVersion: 1 },
      { folderId: 'qc', parentFolderId: 'region', name: '质控', libraryVersion: 1 },
    ]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(within(screen.getByRole('navigation', { name: '工作台活动栏' })).getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByText('方法文件夹', { exact: true }));
    await user.click(screen.getByRole('button', { name: '打开文件夹 区域' }));
    await user.click(screen.getByRole('button', { name: '打开文件夹 质控' }));
    expect(screen.getByRole('tree', { name: '方法库目录树' })).toBeInTheDocument();
    expect(screen.getByRole('separator', { name: '调整目录和方法列表宽度' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '卡片' }));
    screen.getByRole('combobox', { name: '搜索范围' }).focus();
    await user.keyboard('{Enter}');
    const allMethods = await screen.findByRole('option', { name: '全部方法' });
    allMethods.focus();
    await user.keyboard('{Enter}');
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(dialog.getByRole('status')).toHaveTextContent('方法库 / 区域 / 质控');
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '嵌套目录方法');
    await user.type(dialog.getByRole('textbox', { name: '筛选文件夹路径' }), '不存在');
    expect(dialog.getByText('没有匹配的文件夹。')).toBeInTheDocument();
    expect(dialog.getByRole('status')).toHaveTextContent('方法库 / 区域 / 质控');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));
    expect(api.create).not.toHaveBeenCalled();
    const editor = within(screen.getByRole('tabpanel'));
    await user.click(await editor.findByRole('button', { name: '保存草稿' }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({ folderId: 'qc' }), expect.any(Function)));
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    expect(await screen.findByRole('button', { name: '打开 嵌套目录方法' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: '卡片' })).toHaveAttribute('aria-pressed', 'true');
    const card = screen.getByRole('button', { name: '打开 嵌套目录方法' }).closest('[tabindex="0"]:not(button)') as HTMLElement;
    card.focus();
    await user.keyboard(' ');
    const details = () => within(screen.getByLabelText('方法详情'));
    expect(details().getByRole('heading', { name: '嵌套目录方法' })).toBeInTheDocument();
    await user.click(details().getByRole('button', { name: '关闭详情' }));
    expect(screen.queryByLabelText('方法详情')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '详情' }));
    expect(details().getByRole('heading', { name: '嵌套目录方法' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '收藏 嵌套目录方法' }));
    expect(screen.getByRole('button', { name: '取消收藏 嵌套目录方法' })).toHaveAttribute('aria-pressed', 'true');
    await user.click(within(screen.getByLabelText('当前目录路径')).getByRole('button', { name: '方法库' }));
    expect(details().getByText('选择一个方法或文件夹查看详情。')).toBeInTheDocument();
  }, 15000);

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
    expect(await screen.findByText(/暂无方法/)).toBeInTheDocument();

    // Closing the dialog must not create a draft.
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    let dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(dialog.getAllByRole('radio')).toHaveLength(6);
    expect(dialog.queryByLabelText('仪器型号')).not.toBeInTheDocument();
    expect(dialog.getByRole('textbox', { name: '方法名称' })).toHaveValue('New_Scan');
    expect(dialog.getByRole('button', { name: '创建并打开编辑器' })).toBeEnabled();
    await user.click(dialog.getByRole('button', { name: '取消' }));
    expect(api.create).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: '新建方法' }));
    dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(dialog.getByRole('radio', { name: 'Scanning quant' })).toBeEnabled();
    expect(dialog.getByRole('radio', { name: 'Time Drive' })).toBeEnabled();
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '首个扫描');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));

    await screen.findByRole('heading', { name: /首个扫描/ });
    const editor = within(screen.getByRole('tabpanel'));
    const methodType = await editor.findByRole('textbox', { name: '方法类型' });
    // The method is persisted only on the first draft save.
    expect(api.create).not.toHaveBeenCalled();
    expect(editor.queryByText('M-001')).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: '校验' }));
    expect(api.validate).toHaveBeenCalledWith('', expect.objectContaining({ configuration: expect.objectContaining({ methodType: 'Scan' }) }));
    expect(api.create).not.toHaveBeenCalled();
    expect(methodType).toHaveValue('Scan');
    expect(methodType).toHaveAttribute('readonly');
    expect(editor.getByRole('textbox', { name: '仪器型号' })).toHaveValue('Lambda 35 Peak');
    expect(editor.getByRole('textbox', { name: '仪器型号' })).toHaveAttribute('readonly');
    await user.click(editor.getByRole('button', { name: '保存草稿' }));
    await screen.findByRole('heading', { name: /首个扫描.*M-001/ });
    expect(api.create).toHaveBeenCalledTimes(1);
    expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      name: '首个扫描', configuration: expect.objectContaining({ methodType: 'Scan' }),
    }), expect.any(Function));
    expect(editor.getByRole('button', { name: '校验' })).toBeEnabled();
    await user.click(editor.getByRole('button', { name: '采集' }));
    expect(editor.getByRole('heading', { name: 'Scan · 采集参数' })).toBeInTheDocument();
    const collection = (name: string) => within(editor.getByRole('region', { name }));
    expect(collection('1. 测量').getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('600');
    expect(collection('1. 测量').getByRole('combobox', { name: '测量模式' })).toBeInTheDocument();
    expect(collection('2. 采集').getByRole('combobox', { name: '扫描速度 (nm/min)' })).toBeInTheDocument();
    expect(collection('2. 采集').getByRole('combobox', { name: '狭缝带宽 (nm)' })).toBeInTheDocument();
    expect(collection('3. 光源与灯切换').getByRole('textbox', { name: '灯切换波长 (nm)' })).toHaveValue('340');
    expect(collection('4. 扫描周期').getByRole('textbox', { name: '扫描次数' })).toHaveValue('1');
    expect(editor.getByRole('group', { name: '扫描估算' })).toHaveTextContent('预计采点：—');

    // Switch back to Method Library tab and create second method
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    expect(within(await screen.findByRole('grid', { name: '方法库列表' })).getByText('Scan')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(dialog.getByRole('radio', { name: 'Scan' })).toBeChecked();
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '波长扫描');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));
    await user.click(within(screen.getByRole('tabpanel')).getByRole('button', { name: '保存草稿' }));
    await screen.findByRole('heading', { name: /波长扫描.*M-002/ });

    // Reopening a method saved from a new tab focuses that tab instead of duplicating it.
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    await user.click(await screen.findByRole('button', { name: /打开.*首个扫描/ }));
    expect(screen.getAllByRole('tab', { name: /首个扫描/ })).toHaveLength(1);

    // Search by code and no-match
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    const libraryPanel = () => screen.getByRole('tabpanel');
    const search = within(libraryPanel()).getByRole('textbox', { name: '搜索方法' });
    search.focus();
    await user.keyboard('M-002');
    expect(search).toHaveValue('M-002');
    await waitFor(() => {
      const table = within(libraryPanel()).getByRole('grid', { name: '方法库列表' });
      expect(within(table).getByText('M-002')).toBeInTheDocument();
      expect(within(table).queryByText('M-001')).not.toBeInTheDocument();
    });

    await user.clear(search);
    await user.keyboard('不存在的方法');
    expect(await within(libraryPanel()).findByText(/未找到匹配的方法/)).toBeInTheDocument();
  }, 25_000);

  it('isolates half-entered values, focus, async saves and validation between method tabs', async () => {
    const user = userEvent.setup();
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
      description: '说明甲',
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
    };
    const m2: ScanMethodDetail = {
      ...m1,
      methodId: 'm2',
      methodCode: 'M-002',
      name: '方法乙',
      description: '说明乙',
    };

    const { api, methods } = createFakeMethodServer([m1, m2]);
    let completeASave!: () => void;
    const pendingA = new Promise<void>((resolve) => { completeASave = resolve; });
    const saveDraft = api.saveDraft;
    api.saveDraft = vi.fn(async (id, payload) => {
      if (id === m1.methodId) await pendingA;
      return saveDraft(id, payload);
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const tabs = within(screen.getByRole('tablist', { name: '工作台文档' }));
    const activePanel = () => screen.getByRole('tabpanel');

    const wave = () => within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' });
    const tabA = () => tabs.getByRole('tab', { name: '方法甲' });
    const tabB = () => tabs.getByRole('tab', { name: '方法乙' });
    const saveActive = () => within(activePanel()).getByRole('button', { name: '保存草稿' });

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    await user.clear(wave());
    await user.type(wave(), '750.');

    // Save B while A has an incomplete decimal, then return to A's field.
    await user.click(tabs.getByRole('tab', { name: '方法库' }));
    await user.click(within(activePanel()).getByRole('button', { name: '打开 方法乙' }));
    await within(activePanel()).findByDisplayValue('方法乙');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    expect(wave()).toHaveValue('600');
    fireEvent.change(wave(), { target: { value: '725' } });
    await user.click(saveActive());
    await within(activePanel()).findByText(/草稿已保存/);
    expect(methods.get('m2')?.configuration.acquisition?.startWavelengthNm).toBe(725);

    await user.click(tabA());
    expect(wave()).toHaveValue('750.');
    expect(wave()).toHaveFocus();
    expect(tabA().closest('.wb-tab')).toHaveAttribute('data-dirty', 'true');
    expect(tabB().closest('.wb-tab')).not.toHaveAttribute('data-dirty');

    // Keyboard tab-strip navigation still retains focus within the tab strip.
    tabA().focus();
    await user.keyboard('{ArrowRight}');
    expect(tabB()).toHaveFocus();
    expect(tabB()).toHaveAttribute('aria-selected', 'true');
    await user.keyboard('{ArrowLeft}');
    expect(tabA()).toHaveFocus();
    expect(tabA()).toHaveAttribute('aria-selected', 'true');

    const originalTab = tabA();
    await user.click(tabs.getByRole('tab', { name: '方法库' }));
    await user.click(within(activePanel()).getByRole('button', { name: '打开 方法甲' }));
    expect(tabs.getAllByRole('tab', { name: '方法甲' })).toHaveLength(1);
    // The library inspector also queries method detail; the editor identity and raw value are the contract.
    expect(tabA()).toBe(originalTab);
    expect(wave()).toHaveValue('750.');
    expect(wave()).toHaveFocus();

    // Reselecting the already active A from the overflow popover restores its field
    // after the modal focus trap has gone away, rather than focusing the popup button.
    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    const openTabs = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(openTabs).getByRole('button', { name: '方法甲' }));
    await waitFor(() => expect(wave()).toHaveFocus());

    // A's completion updates its persisted baseline while B stays active. A's later
    // work remains in A; neither that text nor the response can cross to B.
    fireEvent.change(wave(), { target: { value: '750' } });
    await user.click(saveActive());
    await waitFor(() => expect(api.saveDraft).toHaveBeenCalledWith('m1', expect.anything()));
    fireEvent.change(wave(), { target: { value: '755' } });
    await user.click(tabB());
    expect(wave()).toHaveValue('725');
    completeASave();
    await waitFor(() => expect(methods.get('m1')?.configuration.acquisition?.startWavelengthNm).toBe(750));
    expect(tabB()).toHaveAttribute('aria-selected', 'true');
    expect(wave()).toHaveValue('725');

    await user.click(tabA());
    await within(activePanel()).findByText(/当前工作副本与已保存版本不同/);
    expect(wave()).toHaveValue('755');
    expect(tabA().closest('.wb-tab')).toHaveAttribute('data-dirty', 'true');

    // Speed-interval mismatch -> validate -> field error; then edit invalidates validation
    await user.click(within(activePanel()).getByRole('combobox', { name: '扫描速度 (nm/min)' }));
    await user.click(screen.getByRole('option', { name: '8 · 960 nm/min' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '采点间隔 (nm)' }), { target: { value: '0.2' } });
    await user.click(within(activePanel()).getByRole('button', { name: '校验' }));
    const intervalField = within(activePanel()).getByRole('textbox', { name: '采点间隔 (nm)' });
    await waitFor(() => {
      expect(intervalField).toHaveAttribute('aria-invalid', 'true');
      expect(intervalField).toHaveAccessibleDescription(/960 nm\/min/);
    });
    expect(within(activePanel()).getByText(/实际设备准备：/)).toBeInTheDocument();

    await user.click(within(activePanel()).getByRole('button', { name: '常规' }));
    expect(within(activePanel()).getByRole('textbox', { name: '仪器型号' })).toHaveAttribute('readonly');
    await user.click(within(activePanel()).getByRole('button', { name: /在 960 nm\/min 速度下/ }));
    const focusedInterval = within(activePanel()).getByRole('textbox', { name: '采点间隔 (nm)' });
    expect(focusedInterval).toHaveFocus();
    fireEvent.change(focusedInterval, { target: { value: '0.5' } });
    expect(focusedInterval).toHaveAttribute('aria-invalid', 'false');

    const lampSwitch = within(activePanel()).getByRole('textbox', { name: '灯切换波长 (nm)' });
    const uvLamp = within(activePanel()).getByRole('checkbox', { name: 'UV 灯（氘灯）' });
    fireEvent.change(lampSwitch, { target: { value: '350' } });
    await user.click(uvLamp);
    expect(lampSwitch).toBeDisabled();
    expect(lampSwitch).toHaveAccessibleDescription('单灯模式下当前不生效');
    await user.click(uvLamp);
    expect(lampSwitch).toBeEnabled();
    expect(lampSwitch).toHaveValue('350');
  }, 20_000);

  it('publishes V1 and V2 explicitly and opens immutable V1 from version history', async () => {
    const user = userEvent.setup();
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
      description: '说明甲',
      acquisitionType: 'MpWavelengthScan',
      draftVersion: 1,
      configuration: scanConfiguration({
        startWavelengthNm: 750,
        endWavelengthNm: 400,
        intervalNm: 0.5,
        scanSpeedCode: 8,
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

    // Already-published unchanged draft MUST disable Publish and show concise published status
    expect(within(activePanel()).getByRole('button', { name: '发布' })).toBeDisabled();
    expect(within(activePanel()).getByText(/最新已发布 V1/)).toBeInTheDocument();
    expect(within(activePanel()).queryByText(/编辑方法名称与可选说明/)).not.toBeInTheDocument();

    // Edit to single-lamp mode + 700 nm -> save -> publish V2
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    expect(within(activePanel()).queryByText(/选择测量量值/)).not.toBeInTheDocument();
    expect(within(activePanel()).queryByText(/Phoenix 速度码对应的物理扫描速度/)).not.toBeInTheDocument();
    expect(within(activePanel()).queryByText(/Lambda 35 Peak 支持/)).not.toBeInTheDocument();
    await user.click(within(activePanel()).getByRole('checkbox', { name: 'UV 灯（氘灯）' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '700' } });
    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    await within(activePanel()).findByText(/草稿已保存/);
    expect(within(activePanel()).getByRole('button', { name: '发布' })).toBeEnabled();
    await user.click(within(activePanel()).getByRole('button', { name: '发布' }));
    const dialog2 = await screen.findByRole('dialog', { name: '确认发布方法修订' });
    await user.click(within(dialog2).getByRole('button', { name: '确认发布' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(activePanel()).findByText(/已发布版本 V2/);

    await user.click(within(activePanel()).getByRole('button', { name: '版本历史' }));
    await user.click(within(activePanel()).getByRole('button', { name: '查看 V2 只读修订' }));
    expect(await within(activePanel()).findByRole('row', { name: '配置灯切换波长 340 nm' })).toBeInTheDocument();
    expect(within(activePanel()).getByRole('row', { name: '有效灯切换波长 未生效（单灯模式）' })).toBeInTheDocument();

    // Return to the editor's history and select immutable V1.
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    await user.click(within(activePanel()).getByRole('button', { name: '查看 V1 只读修订' }));
    expect(await within(activePanel()).findByText(/只读修订/)).toBeInTheDocument();
    expect(within(activePanel()).getByText('750 nm')).toBeInTheDocument();
    expect(within(activePanel()).getByText(/987.5 nm\/min/)).toBeInTheDocument();
    expect(within(activePanel()).getByText('fixture-frozen-capabilities')).toBeInTheDocument();
    expect(within(activePanel()).getByText('fixture-operator')).toBeInTheDocument();
    expect(within(activePanel()).queryByRole('button', { name: '保存草稿' })).not.toBeInTheDocument();
    await user.keyboard('{Control>}s{/Control}');
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
  }, 20_000);

  it('routes Ctrl or Command Shift+S to the guarded method Save As without changing ordinary Save', async () => {
    const user = userEvent.setup();
    const name = 'Shortcut Scan';
    const method: ScanMethodDetail = {
      methodId: 'm1', methodCode: 'M-001', name, description: null, acquisitionType: 'MpWavelengthScan',
      draftVersion: 1, hasUnpublishedChanges: true, effectiveLampSwitchWavelengthNm: 340,
      latestPublishedRevision: null, revisions: [], createdAtUtc: '2026-12-07T08:00:00Z', updatedAtUtc: '2026-12-07T08:00:00Z',
      configuration: scanConfiguration({
        startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
        measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
        visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
      }),
    };
    const { api } = createFakeMethodServer([method]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const active = () => within(screen.getAllByRole('tabpanel').find((panel) => panel.classList.contains('wb-document'))!);
    const shiftSave = () => user.keyboard('{Control>}{Shift>}s{/Shift}{/Control}');
    const saveAs = () => screen.queryByRole('dialog', { name: '另存为方法' });

    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    await user.click(await active().findByRole('button', { name: '打开 ' + name }));
    await user.click(active().getByRole('button', { name: '采集' }));
    const wavelength = active().getByRole('textbox', { name: '起始波长 (nm)' });
    wavelength.focus();
    fireEvent.change(wavelength, { target: { value: '620.' } });

    await shiftSave();
    const copy = within(await screen.findByRole('dialog', { name: '另存为方法' }));
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    const copyName = copy.getByRole('textbox', { name: '新方法名称' });
    fireEvent.change(copyName, { target: { value: 'Keep typed copy name' } });
    copyName.focus();
    await user.keyboard('{Meta>}{Shift>}s{/Shift}{/Meta}');
    await user.keyboard('{Control>}s{/Control}');
    expect(screen.getAllByRole('dialog')).toHaveLength(1);
    expect(copyName).toHaveValue('Keep typed copy name');
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(copy.getByRole('button', { name: '保存独立副本' }));
    expect(await copy.findByText('起始波长必须为有效数值。')).toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
    await user.click(copy.getByRole('button', { name: '取消' }));
    await waitFor(() => expect(saveAs()).not.toBeInTheDocument());
    expect(wavelength).toHaveValue('620.');

    fireEvent.change(wavelength, { target: { value: '620' } });
    wavelength.focus();
    await user.keyboard('{Control>}s{/Control}');
    expect(await active().findByText(/草稿已保存/)).toBeInTheDocument();
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
    await user.keyboard('{Meta>}{Shift>}s{/Shift}{/Meta}');
    const metaCopy = within(await screen.findByRole('dialog', { name: '另存为方法' }));
    await user.click(metaCopy.getByRole('button', { name: '取消' }));
    await waitFor(() => expect(saveAs()).not.toBeInTheDocument());

    await user.click(active().getByRole('button', { name: '样品信息' }));
    await user.click(active().getByRole('button', { name: 'Format Table' }));
    expect(active().getByRole('heading', { name: 'Format Table · 样品表' })).toBeInTheDocument();
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    expect(active().getByRole('heading', { name: 'Format Table · 样品表' })).toBeInTheDocument();
    await user.click(active().getByRole('button', { name: '取消' }));

    await user.click(active().getByRole('button', { name: '发布' }));
    const publish = within(await screen.findByRole('dialog', { name: '确认发布方法修订' }));
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    await user.click(publish.getByRole('button', { name: '确认发布' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(active().getByRole('button', { name: '版本历史' }));
    await user.click(await active().findByRole('button', { name: '查看 V1 只读修订' }));
    await active().findByText(/冻结只读副本/);
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
  }, 20_000);

  it('reserves F5 while a background method has unsaved input, but not for a clean Library', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const active = () => within(screen.getByRole('tabpanel'));
    const library = () => screen.getByRole('tab', { name: /^方法库$/u });
    const method = () => screen.getByRole('tab', { name: /^F5 草稿$/u });
    const wavelength = () => active().getByRole('textbox', { name: '起始波长 (nm)' });
    const f5 = () => fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F5', cancelable: true });
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    expect(f5()).toBe(true);
    await user.click(await active().findByRole('button', { name: '新建方法' }));
    const create = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.clear(create.getByRole('textbox', { name: '方法名称' }));
    await user.type(create.getByRole('textbox', { name: '方法名称' }), 'F5 草稿');
    await user.click(create.getByRole('button', { name: '创建并打开编辑器' }));
    await user.click(await active().findByRole('button', { name: '保存草稿' }));
    expect(await active().findByText(/草稿已保存/)).toBeInTheDocument();
    await user.click(active().getByRole('button', { name: '采集' }));
    wavelength().focus();
    fireEvent.change(wavelength(), { target: { value: '620.' } });
    expect(f5()).toBe(false);

    await user.click(library());
    expect(f5()).toBe(false);
    await user.click(method());
    expect(wavelength()).toHaveValue('620.');
    expect(wavelength()).toHaveFocus();
    expect(api.create).toHaveBeenCalledTimes(1);
    expect(api.saveDraft).not.toHaveBeenCalled();

    fireEvent.change(wavelength(), { target: { value: '600' } });
    await user.click(library());
    expect(f5()).toBe(true);
  }, 20_000);

  it('routes button, shortcut and modal save to current raw input; issues and section counts share focus targets', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const active = () => within(screen.getByRole('tabpanel'));
    const scanField = () => active().getByRole('textbox', { name: '起始波长 (nm)' });
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await active().findByRole('button', { name: '新建方法' }));
    const create = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.clear(create.getByRole('textbox', { name: '方法名称' }));
    await user.type(create.getByRole('textbox', { name: '方法名称' }), '校验路径');
    await user.click(create.getByRole('button', { name: '创建并打开编辑器' }));
    await user.click(await active().findByRole('button', { name: '采集' }));
    scanField().focus();
    fireEvent.change(scanField(), { target: { value: '712.' } });
    const inspector = () => within(active().getByRole('complementary', { name: '方法检查器' }));
    expect(inspector().getByRole('heading', { name: '问题 (1)' })).toBeInTheDocument();
    expect(active().getByRole('button', { name: '采集' })).toHaveAccessibleDescription('1 项问题');

    // A focused text input owns native undo; document history runs only outside it.
    const textUndo = fireEvent.keyDown(scanField(), { key: 'z', ctrlKey: true });
    expect(textUndo).toBe(true);
    expect(scanField()).toHaveValue('712.');
    await user.keyboard('{Control>}s{/Control}');
    expect(scanField()).toHaveValue('712.');
    expect(api.create).not.toHaveBeenCalled();
    expect(scanField()).toHaveAccessibleDescription(/起始波长必须为有效数值/);

    await user.click(active().getByRole('button', { name: '保存草稿' }));
    expect(api.create).not.toHaveBeenCalled();
    await user.click(active().getByRole('button', { name: '常规' }));
    await user.click(inspector().getByRole('button', { name: '起始波长必须为有效数值。' }));
    expect(scanField()).toHaveFocus();
    expect(scanField()).toHaveValue('712.');

    const close = screen.getByRole('button', { name: '关闭 校验路径' });
    await user.click(close);
    const modal = within(await screen.findByRole('dialog', { name: /保存 校验路径 的草稿/ }));
    modal.getByRole('button', { name: '取消关闭' }).focus();
    await user.keyboard('{Control>}zs{/Control}');
    expect(api.create).not.toHaveBeenCalled();
    await user.click(modal.getByRole('button', { name: '保存并关闭' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.create).not.toHaveBeenCalled();
    expect(scanField()).toHaveValue('712.');

    await user.click(active().getByRole('button', { name: '撤销' }));
    expect(scanField()).toHaveValue('600');
    expect(inspector().getByRole('heading', { name: '问题 (0)' })).toBeInTheDocument();
    await user.keyboard('{Control>}{Shift>}z{/Shift}{/Control}');
    expect(scanField()).toHaveValue('712.');
    expect(inspector().getByRole('heading', { name: '问题 (1)' })).toBeInTheDocument();
    const lamp = active().getByRole('checkbox', { name: 'UV 灯（氘灯）' });
    lamp.focus();
    await user.keyboard(' ');
    expect(lamp).not.toBeChecked();
    expect(lamp).toHaveFocus();
    await user.keyboard('{Control>}z{/Control}');
    expect(lamp).toBeChecked();
    expect(lamp).toHaveFocus();
    await user.keyboard('{Control>}y{/Control}');
    expect(lamp).not.toBeChecked();
    await user.keyboard('{Control>}z{/Control}');
    expect(lamp).toBeChecked();

    fireEvent.change(scanField(), { target: { value: '712.25' } });
    vi.mocked(api.create).mockRejectedValueOnce(new MethodCommandError(400, 'FolderDoesNotExist', '文件夹已不存在。', [
      { field: 'folderId', code: 'FolderDoesNotExist', message: '文件夹已不存在。', severity: 'error' },
    ]));
    await user.keyboard('{Control>}s{/Control}');
    expect(await inspector().findByText('文件夹已不存在。')).toBeInTheDocument();
    expect(inspector().queryByRole('button', { name: '文件夹已不存在。' })).not.toBeInTheDocument();
    expect(active().getByRole('button', { name: '采集' })).not.toHaveAttribute('aria-description');
    expect(active().getByRole('button', { name: '常规' })).not.toHaveAttribute('aria-description');
    await user.keyboard('{Control>}s{/Control}');
    await waitFor(() => expect(api.create).toHaveBeenCalledTimes(2));
    expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 712.25 }) }),
    }), expect.any(Function));
  }, 20_000);

  it('guards dirty method close with consequence notice, keeps tab open on save failure or conflict, and supports discard/cancel', async () => {
    const user = userEvent.setup();
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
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
    };

    const { api, methods } = createFakeMethodServer([m1]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const activePanel = () => screen.getByRole('tabpanel');

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '750' } });

    // Close dirty tab -> notice visible -> Cancel restores focus and preserves edit
    const closeBtn = screen.getByRole('button', { name: '关闭 方法甲' });
    await user.click(closeBtn);
    const dirtyDialog = await screen.findByRole('dialog');
    expect(within(dirtyDialog).getByText(/保存草稿仅保存当前编辑草稿，不会触发发布版本或启动仪器采集/)).toBeInTheDocument();
    expect(within(dirtyDialog).getByText(/关闭标签页不会停止正在进行的仪器采集或工作流实例/)).toBeInTheDocument();
    await user.click(within(dirtyDialog).getByRole('button', { name: '取消关闭' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole('button', { name: '关闭 方法甲' })).toHaveFocus());
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('750');

    // Close dirty tab with validation/network save failure -> tab remains open and dirty with error
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '0x258' } });
    await user.click(screen.getByRole('button', { name: '关闭 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '保存并关闭' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('tab', { name: '方法甲' })).toBeInTheDocument();
    const startFieldAfterError = within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' });
    expect(startFieldAfterError).toHaveValue('0x258');
    expect(startFieldAfterError).toHaveAccessibleDescription(/起始波长必须为有效数值/);

    // Fix number, then simulate concurrent update on server so Save & Close hits 409 conflict
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '7.8e2' } });
    methods.set('m1', {
      ...m1,
      draftVersion: 2,
      name: '方法甲-服务端更新',
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, endWavelengthNm: 320 }),
    });

    await user.click(screen.getByRole('button', { name: '关闭 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '保存并关闭' }));

    // Tab stays open & dirty, Version Conflict Dialog opens automatically
    const conflictDialog = await screen.findByRole('dialog', { name: /保存冲突/ });
    expect(screen.getByRole('tab', { name: '方法甲', hidden: true })).toBeInTheDocument();
    expect(within(conflictDialog).getByText('服务端最新 (v2)')).toBeInTheDocument();
    await user.click(within(conflictDialog).getByRole('button', { name: '取消并保留' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('tab', { name: '方法甲' })).toBeInTheDocument();

    // Discard changes closes tab without saving
    await user.click(screen.getByRole('button', { name: '关闭 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '放弃更改' }));
    await waitFor(() => expect(screen.queryByRole('tab', { name: '方法甲' })).not.toBeInTheDocument());
  }, 20_000);

  it('displays the conflict diff, preserves copies, and requires fresh confirmation if the remote draft advances before reload', async () => {
    const user = userEvent.setup();
    const v1Parameters: MpWavelengthScanParameters = {
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 2,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    };
    const v1Summary = {
      revisionId: 'rev-1',
      methodId: 'm1',
      methodCode: 'M-001',
      methodName: '基准方法',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 1,
      parameters: structuredClone(v1Parameters),
      effectiveLampSwitchWavelengthNm: 340,
      expectedPointCount: 201,
      scanSpeedNmPerMin: 480,
      resultUnit: 'A',
      publishedAtUtc: '2026-12-07T08:05:00Z',
    };
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '基准方法',
      description: '初始说明',
      acquisitionType: 'MpWavelengthScan',
      draftVersion: 1,
      configuration: scanConfiguration(v1Parameters),
      effectiveLampSwitchWavelengthNm: 340,
      hasUnpublishedChanges: false,
      latestPublishedRevision: v1Summary,
      revisions: [v1Summary],
      createdAtUtc: '2026-12-07T08:00:00Z',
      updatedAtUtc: '2026-12-07T08:05:00Z',
    };

    const { api, methods, revisions } = createFakeMethodServer([m1]);
    revisions.set('rev-1', {
      ...v1Summary,
      methodDescription: '初始说明',
      parameters: structuredClone(v1Parameters),
      semanticDigest: 'digest-1',
    });

    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const activePanel = () => screen.getByRole('tabpanel');

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 基准方法' }));
    await within(activePanel()).findByDisplayValue('基准方法');

    // Local working copy edits
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '750' } });

    // Simulate Session A saving v2 on server
    methods.set('m1', {
      ...m1,
      draftVersion: 2,
      name: '基准方法-服务端V2草稿',
      description: '服务端修改说明',
      hasUnpublishedChanges: true,
      configuration: scanConfiguration({
        ...m1.configuration.acquisition!,
        endWavelengthNm: 350,
        slitBandwidthNm: 4,
      }),
    });

    // Save triggers 409 Conflict Dialog
    const saveBtn = within(activePanel()).getByRole('button', { name: '保存草稿' });
    await user.click(saveBtn);

    const dialog = await screen.findByRole('dialog', { name: /保存冲突/ });
    const diffTable = within(dialog).getByRole('table', { name: '版本冲突字段对比' });
    expect(within(diffTable).getByText('方法名称')).toBeInTheDocument();
    expect(within(diffTable).getByText('方法说明')).toBeInTheDocument();
    expect(within(diffTable).getByText('起始波长')).toBeInTheDocument();
    expect(within(diffTable).getByText('结束波长')).toBeInTheDocument();
    expect(within(diffTable).getByText('采点间隔')).toBeInTheDocument();
    expect(within(diffTable).getByText('扫描速度')).toBeInTheDocument();
    expect(within(diffTable).getByText('测量模式')).toBeInTheDocument();
    expect(within(diffTable).getByText('狭缝带宽')).toBeInTheDocument();
    expect(within(diffTable).getByText('UV 灯')).toBeInTheDocument();
    expect(within(diffTable).getByText('可见光灯')).toBeInTheDocument();
    expect(within(diffTable).getByText('灯切换波长')).toBeInTheDocument();
    expect(within(diffTable).getByText('750 nm')).toBeInTheDocument();
    expect(within(diffTable).getByText('350 nm')).toBeInTheDocument();
    expect(within(diffTable).getByText('基准方法-服务端V2草稿')).toBeInTheDocument();

    // 1) Cancel & keep -> closes dialog, restores focus to Save button, preserves working copy
    await user.click(within(dialog).getByRole('button', { name: '取消并保留' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(within(activePanel()).getByRole('button', { name: '保存草稿' })).toHaveFocus());
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('750');

    // Reopen conflict dialog -> 2) Save as new draft creates M-002 and keeps M-001 + V1 intact
    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    const dialogForSaveAs = await screen.findByRole('dialog', { name: /保存冲突/ });
    await user.click(within(dialogForSaveAs).getByRole('button', { name: '另存为新草稿' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    // New tab opened for M-002 with working copy 750 nm
    await within(activePanel()).findByText('M-002');
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('750');

    // Method Library lists M-002 and M-001 (with V1 intact)
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    const libTable = await within(activePanel()).findByRole('grid', { name: '方法库列表' });
    expect(within(libTable).getAllByRole('row')).toHaveLength(3);
    const librarySearch = within(activePanel()).getByRole('textbox', { name: '搜索方法' });
    librarySearch.focus();
    await user.keyboard('M-002');
    const resultsTable = () => within(within(activePanel()).getByRole('grid', { name: '方法库列表' }));
    await waitFor(() => expect(resultsTable().getByText('M-002')).toBeInTheDocument());
    await user.clear(librarySearch);
    librarySearch.focus();
    await user.keyboard('M-001');
    await waitFor(() => expect(resultsTable().getByText('M-001')).toBeInTheDocument());

    // 3) Confirmed reload on M-001 requires explicit second confirmation before overwriting
    await user.click(screen.getByRole('tab', { name: '基准方法-服务端V2草稿' }));
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '790' } });
    methods.set('m1', {
      ...methods.get('m1')!,
      draftVersion: 3,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 680, endWavelengthNm: 350 }),
    });

    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    const dialogForReload = await screen.findByRole('dialog', { name: /保存冲突/ });
    await user.click(within(dialogForReload).getByRole('button', { name: '重载服务端版本' }));
    expect(within(dialogForReload).getByText(/确认放弃当前工作副本.*v3/)).toBeInTheDocument();
    methods.set('m1', {
      ...methods.get('m1')!,
      draftVersion: 4,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 695, endWavelengthNm: 350 }),
    });
    const saves = vi.mocked(api.saveDraft).mock.calls.length;
    await user.click(within(dialogForReload).getByRole('button', { name: '确认重载服务端版本' }));
    const refreshed = within(await screen.findByRole('dialog', { name: /保存冲突/ }));
    expect(await refreshed.findByText('服务端最新 (v4)')).toBeInTheDocument();
    expect(refreshed.getByRole('alert')).toHaveTextContent(/v4.*工作副本已保留/);
    expect(refreshed.getByText('790 nm')).toBeInTheDocument();
    expect(refreshed.getByText('695 nm')).toBeInTheDocument();
    expect(refreshed.queryByRole('button', { name: '确认重载服务端版本' })).not.toBeInTheDocument();
    const reload = refreshed.getByRole('button', { name: '重载服务端版本' });
    await waitFor(() => expect(reload).toHaveFocus());
    expect(api.saveDraft).toHaveBeenCalledTimes(saves);

    await user.click(reload);
    expect(refreshed.getByText(/确认放弃当前工作副本.*v4/)).toBeInTheDocument();
    await user.click(refreshed.getByRole('button', { name: '确认重载服务端版本' }));
    await waitFor(() => expect(document.activeElement?.closest('[role=tabpanel]')?.id).toBe(activePanel().id));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('695');
    expect(api.saveDraft).toHaveBeenCalledTimes(saves);
    expect(within(activePanel()).getByRole('button', { name: '保存草稿' })).toBeDisabled();
  }, 25_000);

  it('isolates in-flight save settlement when switching tabs and preserves subsequent edits', async () => {
    const user = userEvent.setup();
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '方法甲',
      description: null,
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
    };
    const m2: ScanMethodDetail = {
      ...m1,
      methodId: 'm2',
      methodCode: 'M-002',
      name: '方法乙',
    };

    const { api, methods } = createFakeMethodServer([m1, m2]);
    let rejectDeferredSave!: (err: Error) => void;
    const baseSave = api.saveDraft;
    api.saveDraft = vi.fn((id, payload) => {
      if (id === 'm1') {
        return new Promise<ScanMethodDetail>((_resolve, reject) => {
          rejectDeferredSave = reject;
        });
      }
      return baseSave(id, payload);
    });

    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const activePanel = () => screen.getByRole('tabpanel');

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(screen.getByRole('tab', { name: '方法库' }));
    await user.click(within(activePanel()).getByRole('button', { name: '打开 方法乙' }));
    await within(activePanel()).findByDisplayValue('方法乙');

    // Switch to Method 1, edit, submit save (in flight), make a subsequent edit, then switch to Method 2
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '710' } });
    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' }), { target: { value: '735' } });

    await user.click(screen.getByRole('tab', { name: '方法乙' }));
    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('600');

    // Settle Method 1 with 409 conflict while Method 2 is active -> MUST NOT open modal over Method 2 or corrupt Method 2
    const serverV2 = {
      ...m1,
      draftVersion: 2,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, endWavelengthNm: 360 }),
    };
    methods.set('m1', serverV2);
    rejectDeferredSave(new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, serverV2));

    await waitFor(() => expect(screen.getByRole('tab', { name: '方法乙' })).toHaveAttribute('aria-selected', 'true'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('600');

    // Switch back to Method 1 -> conflict dialog opens for Method 1 and subsequent edit 735 nm is preserved
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    const conflictDialog = await screen.findByRole('dialog', { name: /保存冲突/ });
    expect(within(conflictDialog).getByText('735 nm')).toBeInTheDocument();
    await user.click(within(conflictDialog).getByRole('button', { name: '取消并保留' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(activePanel()).getByRole('textbox', { name: '起始波长 (nm)' })).toHaveValue('735');
  }, 20_000);

  it('handles publish 409 conflict, renders cleanly in dark mode, and restores focus to Publish button on Escape', async () => {
    const user = userEvent.setup();
    const m1: ScanMethodDetail = {
      methodId: 'm1',
      methodCode: 'M-001',
      name: '发布冲突方法',
      description: '基准说明',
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
    };

    const { api, methods } = createFakeMethodServer([m1]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    // Toggle dark theme before triggering conflict
    await user.click(screen.getByRole('button', { name: '切换深色主题' }));

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    const activePanel = () => screen.getByRole('tabpanel');

    await user.click(await within(activePanel()).findByRole('button', { name: '打开 发布冲突方法' }));
    await within(activePanel()).findByDisplayValue('发布冲突方法');

    // Simulate Session A saving v2 while Session B is still clean on v1
    methods.set('m1', {
      ...m1,
      draftVersion: 2,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 640 }),
    });

    await user.click(within(activePanel()).getByRole('button', { name: '发布' }));
    const confirmDialog = await screen.findByRole('dialog', { name: '确认发布方法修订' });
    await user.click(within(confirmDialog).getByRole('button', { name: '确认发布' }));

    const conflictDialog = await screen.findByRole('dialog', { name: /发布冲突/ });
    expect(within(conflictDialog).getByText('640 nm')).toBeInTheDocument();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(within(activePanel()).getByRole('button', { name: '发布' })).toHaveFocus());
    expect(within(activePanel()).getByRole('button', { name: '查看冲突详情' })).toBeInTheDocument();
  }, 20_000);

  it('clarifies that offline methods can save drafts without offering unsupported publishing', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    const model = within(dialog.getByRole('group', { name: '目标仪器型号' }));
    const thermal = () => dialog.getByRole('radio', { name: 'Thermal denaturation' });
    const offlineMessage = '可创建、编辑草稿，校验通过后可保存；当前 Flow Pilot 暂不能发布或运行此组合。';

    expect(thermal()).toBeDisabled();
    expect(dialog.getByText('Lambda 35 Peak 没有热变性硬件，不提供热变性方法。')).toBeInTheDocument();
    expect(dialog.queryByText(/可创建、编辑草稿，校验通过后可保存/)).not.toBeInTheDocument();
    await user.click(model.getByRole('button', { name: 'Lambda 365+' }));
    expect(thermal()).toBeEnabled();
    expect(dialog.getByText(`Scan：${offlineMessage}`)).toBeInTheDocument();
    await user.click(dialog.getByRole('radio', { name: 'Wavelength program' }));
    expect(dialog.getByText(`Wavelength program：${offlineMessage}`)).toBeInTheDocument();
    await user.click(model.getByRole('button', { name: 'Lambda 35 Peak' }));
    expect(thermal()).toBeDisabled();
    expect(dialog.getByRole('radio', { name: 'Wavelength program' })).toBeChecked();
    expect(dialog.getByText(`Wavelength program：${offlineMessage}`)).toBeInTheDocument();
    await user.clear(dialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(dialog.getByRole('textbox', { name: '方法名称' }), '离线波长程序');
    await user.click(dialog.getByRole('button', { name: '创建并打开编辑器' }));

    const editor = within(screen.getByRole('tabpanel'));
    expect(await editor.findByText('方法能力：可编辑草稿，校验通过后可保存；当前 Flow Pilot 暂不能发布或运行此组合')).toBeInTheDocument();
    expect(editor.queryByText(/实际设备准备：/)).not.toBeInTheDocument();
    expect(editor.getByRole('button', { name: '发布' })).toBeDisabled();
    await user.click(editor.getByRole('button', { name: '保存草稿' }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      configuration: expect.objectContaining({ methodType: 'WavelengthProgram', instrumentModel: 'Lambda 35 Peak' }),
    })));
  }, 20000);

  it('allows selecting, saving, validating, and publishing a PercentTransmittance (%T) method revision', async () => {
    const user = userEvent.setup();
    const { api, methods } = createFakeMethodServer();

    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: '工作台活动栏' }));
    await user.click(activity.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '新建方法' }));
    const createDialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(createDialog.getByRole('radio', { name: 'Wavelength program' })).toBeEnabled();
    expect(createDialog.getByRole('radio', { name: 'Time Drive' })).toBeEnabled();
    await user.clear(createDialog.getByRole('textbox', { name: '方法名称' }));
    await user.type(createDialog.getByRole('textbox', { name: '方法名称' }), '透射率方法');
    await user.click(createDialog.getByRole('button', { name: '创建并打开编辑器' }));

    const activePanel = () => screen.getByRole('tabpanel');
    await screen.findByRole('heading', { name: /透射率方法/ });

    await user.click(within(activePanel()).getByRole('button', { name: '采集' }));
    const modeSelect = within(activePanel()).getByRole('combobox', { name: '测量模式' });
    await user.click(modeSelect);
    const pctTOption = await screen.findByRole('option', { name: '透射率 (%T)' });
    expect(pctTOption).not.toHaveAttribute('aria-disabled', 'true');
    await user.click(pctTOption);

    await user.click(within(activePanel()).getByRole('button', { name: '保存草稿' }));
    await waitFor(() => {
      expect(methods.get('method-1')?.configuration.acquisition!.measurementMode).toBe('PercentTransmittance');
    });

    await user.click(within(activePanel()).getByRole('button', { name: '发布' }));
    const confirmDialog = await screen.findByRole('dialog', { name: '确认发布方法修订' });
    expect(within(confirmDialog).getByText(/透射率 \(%T\)/)).toBeInTheDocument();
    await user.click(within(confirmDialog).getByRole('button', { name: '确认发布' }));

    await waitFor(() => {
      expect(methods.get('method-1')?.latestPublishedRevision?.resultUnit).toBe('%T');
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });

    await user.click(within(activePanel()).getByRole('button', { name: '版本历史' }));
    await user.click(await within(activePanel()).findByRole('button', { name: '查看 V1 只读修订' }));
    const revPanel = screen.getByRole('tabpanel');
    expect(await within(revPanel).findByText('透射率 (%T)')).toBeInTheDocument();
    expect(within(revPanel).getByText(/Scan · Lambda 35 Peak/)).toBeInTheDocument();
  }, 20_000);

  it('renders archived methods as read-only while keeping version history accessible (#46)', async () => {
    const user = userEvent.setup();
    const params: MpWavelengthScanParameters = {
      startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
      visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
    };
    const revSummary = {
      revisionId: 'rev-1',
      methodId: 'archived-1',
      methodCode: 'M-ARC',
      methodName: '已归档方法',
      acquisitionType: 'MpWavelengthScan' as const,
      methodType: 'Scan' as const,
      revisionNumber: 1,
      draftVersion: 1,
      parameters: params,
      effectiveLampSwitchWavelengthNm: 340,
      expectedPointCount: 201,
      scanSpeedNmPerMin: 480,
      resultUnit: 'A',
      publishedAtUtc: '2026-12-07T08:11:00Z',
    };
    const archivedMethod: ScanMethodDetail = {
      methodId: 'archived-1',
      methodCode: 'M-ARC',
      name: '已归档方法',
      description: '归档说明',
      acquisitionType: 'MpWavelengthScan',
      methodType: 'Scan',
      folderId: null,
      draftVersion: 1,
      configuration: scanConfiguration(params),
      effectiveLampSwitchWavelengthNm: 340,
      hasUnpublishedChanges: false,
      latestPublishedRevision: revSummary,
      revisions: [revSummary],
      archivedAtUtc: '2026-12-20T01:00:00Z',
      createdAtUtc: '2026-12-07T08:00:00Z',
      updatedAtUtc: '2026-12-20T01:00:00Z',
    };
    const { api, revisions } = createFakeMethodServer([archivedMethod]);
    revisions.set('rev-1', {
      ...revSummary,
      methodDescription: '归档说明',
      semanticDigest: 'digest-1',
      publication: {
        configuration: structuredClone(archivedMethod.configuration),
        scanSpeedNmPerMin: 480,
        resultUnit: 'A',
        capabilityVersion: 'fixture-frozen-capabilities',
        validationVersion: 'fixture-frozen-validation',
        processingAlgorithmVersion: null,
        resourceReferences: [],
        publishedBy: 'fixture-operator',
      },
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 已归档方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '已归档方法' }));

    expect(editor.getByRole('status')).toHaveTextContent('已归档（只读）');
    expect(editor.getByRole('textbox', { name: /方法名称/ })).toBeDisabled();
    expect(editor.getByRole('textbox', { name: /方法说明/ })).toBeDisabled();
    expect(editor.getByRole('button', { name: '保存草稿' })).toBeDisabled();
    expect(editor.getByRole('button', { name: '发布' })).toBeDisabled();
    expect(editor.getByRole('button', { name: '另存为' })).toBeDisabled();

    const nav = within(editor.getByRole('navigation', { name: '方法配置分区' }));
    await user.click(nav.getByRole('button', { name: '采集' }));
    expect(editor.getByRole('textbox', { name: /起始波长/ })).toBeDisabled();

    await user.click(nav.getByRole('button', { name: '样品信息' }));
    expect(editor.getByRole('heading', { name: '冻结的样品信息' })).toBeVisible();
    expect(editor.queryByRole('button', { name: 'Format Table' })).not.toBeInTheDocument();

    await user.click(nav.getByRole('button', { name: /^版本历史/ }));
    const viewRevBtn = await editor.findByRole('button', { name: '查看 V1 只读修订' });
    expect(viewRevBtn).toBeEnabled();
    await user.click(viewRevBtn);
    expect(await within(screen.getByRole('tabpanel')).findByText(/Scan · Lambda 35 Peak/)).toBeInTheDocument();

    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(api.publish).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 20_000);

  it('passes methodType to EquationTextDialog so Scan equations show Processing (#43)', async () => {
    const user = userEvent.setup();
    const params: MpWavelengthScanParameters = {
      startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
      visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
    };
    const method: ScanMethodDetail = {
      methodId: 'eq-1',
      methodCode: 'M-EQ1',
      name: '公式链方法',
      description: null,
      acquisitionType: 'MpWavelengthScan',
      methodType: 'Scan',
      folderId: null,
      draftVersion: 1,
      configuration: {
        ...scanConfiguration(params),
        processing: {
          preProcessChain: [{
            id: 'step-eq-1',
            type: 'Equation',
            name: 'Custom Eq',
            enabled: true,
            dependsOn: [],
            parameters: { variableName: 'EqOut' },
            equation: { kind: 'Formula', text: '1 + 2', operands: [] },
          }],
          postProcessChain: [],
        },
      },
      effectiveLampSwitchWavelengthNm: 340,
      hasUnpublishedChanges: true,
      latestPublishedRevision: null,
      revisions: [],
      createdAtUtc: '2026-12-07T08:00:00Z',
      updatedAtUtc: '2026-12-07T08:00:00Z',
    };
    const { api } = createFakeMethodServer([method]);
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 公式链方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '公式链方法' }));
    const nav = within(editor.getByRole('navigation', { name: '方法配置分区' }));
    await user.click(nav.getByRole('button', { name: 'Processing' }));
    await user.click(await editor.findByRole('button', { name: 'Edit Formula separately' }));

    const dialog = within(await screen.findByRole('dialog', { name: /Equation Studio/i }));
    expect(dialog.getByText('Processing')).toBeInTheDocument();
    expect(dialog.queryByText('Pre-Processing')).not.toBeInTheDocument();
  }, 20_000);

  it('opens Format Table when locating displayColumn or replicates issues (#19, #45)', async () => {
    const user = userEvent.setup();
    const params: MpWavelengthScanParameters = {
      startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
      visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
    };
    const method: ScanMethodDetail = {
      methodId: 'fmt-issue-1',
      methodCode: 'M-FMT',
      name: '格式问题方法',
      description: null,
      acquisitionType: 'MpWavelengthScan',
      methodType: 'Scan',
      folderId: null,
      draftVersion: 1,
      configuration: {
        ...scanConfiguration(params),
        sampleTemplate: {
          rows: [],
          columns: [],
          replicatesPerSample: 2,
          display: { columns: [{ columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 }] },
        },
      },
      effectiveLampSwitchWavelengthNm: 340,
      hasUnpublishedChanges: true,
      latestPublishedRevision: null,
      revisions: [],
      createdAtUtc: '2026-12-07T08:00:00Z',
      updatedAtUtc: '2026-12-07T08:00:00Z',
    };
    const { api } = createFakeMethodServer([method]);
    vi.mocked(api.validate).mockResolvedValueOnce({
      isValid: false,
      expectedPointCount: 201,
      effectiveLampSwitchWavelengthNm: 340,
      issues: [
        {
          severity: 'error',
          field: 'configuration.sampleTemplate.display.columns[0].digits',
          code: 'InvalidDisplayDigits',
          message: '显示小数位数无效。',
        },
        {
          severity: 'error',
          field: 'configuration.sampleTemplate.replicatesPerSample',
          code: 'InvalidReplicates',
          message: '重复次数无效。',
        },
      ],
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 格式问题方法' }));
    const editor = () => within(screen.getByRole('tabpanel', { name: '格式问题方法' }));
    await user.click(editor().getByRole('button', { name: '校验' }));

    const inspector = () => within(editor().getByRole('complementary', { name: '方法检查器' }));
    await user.click(await inspector().findByRole('button', { name: /显示小数位数无效/ }));
    expect(await editor().findByRole('heading', { name: 'Format Table · 样品表' })).toBeInTheDocument();
    expect(editor().getByRole('tab', { name: '列' })).toHaveAttribute('aria-selected', 'true');

    await user.click(editor().getByRole('button', { name: '取消' }));
    const nav = within(editor().getByRole('navigation', { name: '方法配置分区' }));
    expect(nav.getByRole('button', { name: /^样品信息/ })).toHaveAttribute('aria-current', 'true');
    await user.click(inspector().getByRole('tab', { name: /^问题 \(/ }));
    await user.click(await inspector().findByRole('button', { name: /重复次数无效/ }));
    expect(await editor().findByRole('heading', { name: 'Format Table · 样品表' })).toBeInTheDocument();
    expect(editor().getByRole('tab', { name: '表格设置' })).toHaveAttribute('aria-selected', 'true');
  }, 20_000);

  it('allows switching accessory panes to inspect an archived method while keeping controls disabled', async () => {
    const user = userEvent.setup();
    const model = 'Lambda 45';
    const referenceAcquisition = {
      startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    };
    const archivedRoutine: ScanMethodDetail = {
      methodId: 'archived-routine', methodCode: 'M-ARCR', name: '已归档附件方法', description: null,
      methodType: 'Scan', acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: false,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      archivedAtUtc: '2026-12-20T01:00:00Z',
      createdAtUtc: '2026-12-20T01:00:00Z', updatedAtUtc: '2026-12-20T01:00:00Z',
      peltierDecimalText: { targetTemperatureC: '-4' },
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: model, referenceAcquisition,
        accessories: {
          peltier: {
            enabled: true, kind: 'Routine', targetTemperatureC: -4,
            routine: { temperatureControl: true, externalProbe: false },
          },
        },
      },
    };
    const { api } = createFakeMethodServer([archivedRoutine]);
    api.getReferenceScanProfile = vi.fn(async () => ({
      targetModel: model, defaults: referenceAcquisition, speeds: [], slits: [2],
      minLampSwitchWavelengthNm: 280, maxLampSwitchWavelengthNm: 450, linearCellChangerSlotCounts: [8],
      referenceTemperature: { controllerKind: 'Routine', linkedCellChangerSlotCounts: [] },
    }));
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: '打开 方法库' }));
    await user.click(await screen.findByRole('button', { name: '打开 已归档附件方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '已归档附件方法' }));
    await user.click(within(editor.getByRole('navigation', { name: '方法配置分区' })).getByRole('button', { name: '附件' }));

    const accessoryMenu = within(editor.getByRole('group', { name: '附件配置' }));
    const routineTab = accessoryMenu.getByRole('button', { name: 'Routine Peltier' });
    const cellChangerTab = accessoryMenu.getByRole('button', { name: '线性池架' });
    expect(routineTab).toBeEnabled();
    expect(cellChangerTab).toBeEnabled();
    expect(routineTab).toHaveAttribute('aria-pressed', 'true');
    expect(editor.getByRole('textbox', { name: '目标温度' })).toBeDisabled();

    await user.click(cellChangerTab);
    expect(cellChangerTab).toHaveAttribute('aria-pressed', 'true');
    expect(editor.getByRole('switch', { name: '启用 Linear Cell Changer' })).toBeDisabled();
  }, 20_000);
});
