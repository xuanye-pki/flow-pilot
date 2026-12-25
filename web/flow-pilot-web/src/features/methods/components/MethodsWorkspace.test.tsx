import { changePeltier, defaultPeltier, peltierTextForSettings } from '../domain/methodTemperature';
import { i18n } from '../../../shared/i18n';
import { mockPagedMethodLibrary } from '../api/methodLibraryTestFixture';
import { createFakeMethodApi } from '../api/methodApiTestHelper';
import { defaultScanningQuant } from '../domain/scanningQuantDraft';
import { scanConfiguration, type ScanMethodDetail } from '../store/methodEditorStore';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { Workbench } from '../../../app/Workbench';
import type { FlowPilotApiClient } from '../../measurement/acquisitionApi';
import type { AcquisitionRealtimeClient } from '../../measurement/acquisitionRealtime';
import type { SystemStatusResponse } from '../../measurement/recoveryTypes';
import {
  MethodCommandError,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type MethodValidationResult,
  type MpWavelengthScanParameters,
  type ScanConfiguration,
  type WavelengthScanMethodRevision,
  type WavelengthScanMethodSummary,
} from '../api/methodApi';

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
    { value: 'Absorbance', label: 'Absorbance (A)', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: 'Transmittance (%T)', unit: '%T', enabled: true },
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
      issues.push({ severity: 'error', field: 'name', code: 'InvalidMethodName', message: 'Method name is required.' });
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

  const api: MethodApiClient = createFakeMethodApi({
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
        name: payload?.name ?? 'New wavelength scan method',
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
        scanSpeedNmPerMin: capabilitiesFixture.speeds.find((s) => s.code === rev.parameters!.scanSpeedCode)?.speedNmPerMin ?? 480,
        resultUnit: rev.parameters!.measurementMode === 'Absorbance' ? 'A' : '%T',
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
  });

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

const libraryTitle = i18n.t('shell:nav.documents.methods');
const openLibrary = i18n.t('shell:nav.openItem', { title: libraryTitle });

describe('Method Library and Editor Workspaces', () => {
  it('opens a controlled method read-only while keeping Save as available', async () => {
    const user = userEvent.setup();
    const { api, methods } = createFakeMethodServer();
    const name = 'Approved scan';
    const saved = await api.create({
      requestId: crypto.randomUUID(), name,
      configuration: scanConfiguration({
        startWavelengthNm: 600, endWavelengthNm: 400, intervalNm: 1, scanSpeedCode: 7,
        measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true,
        visibleLampEnabled: true, lampSwitchWavelengthNm: 340,
      }),
    });
    methods.set(saved.methodId, { ...methods.get(saved.methodId)!, lifecycleStatus: 'approved', methodVersion: 2 });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open ' + name }));
    const editor = within(await screen.findByRole('tabpanel', { name }));
    await user.click(await editor.findByRole('button', { name: 'General' }));
    expect(editor.getByDisplayValue(name)).toBeDisabled();
    expect(editor.getByText(/Read-only \(Approved\)/)).toBeVisible();
    expect(editor.getAllByText('v2').length).toBeGreaterThan(0);
    for (const label of ['Save draft', 'Undo', 'Redo'])
      expect(editor.getByRole('button', { name: label })).toBeDisabled();
    expect(editor.getByRole('button', { name: 'Save As' })).toBeEnabled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it('renders Output & Display Options as draft metadata with live precision preview', async () => {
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

    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open ' + name }));
    const editor = within(await screen.findByRole('tabpanel', { name }));
    const nav = within(editor.getByRole('navigation', { name: 'Method Sections' }));
    const section = nav.getByRole('button', { name: /^Output & Options$/u });
    await user.click(section);
    expect(section).toHaveAttribute('aria-current', 'page');

    const output = within(editor.getByRole('region', { name: 'Output & Display Options' }));
    expect(output.queryByText(/not yet consumed by execution or report generation/u)).not.toBeInTheDocument();
    expect(output.getByText('Report & Archiving')).toBeVisible();
    expect(output.getByText('Numeric Precision & Interpolation')).toBeVisible();
    expect(output.getByText('12.3456789 → 12.3457')).toBeVisible();

    expect(editor.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(editor.getByRole('button', { name: 'Undo' })).toBeDisabled();
    await user.click(nav.getByRole('button', { name: /^Sample Info/ }));
    expect(editor.queryByRole('region', { name: 'Output & Display Options' })).not.toBeInTheDocument();
    await user.click(section);
    expect(editor.getByRole('region', { name: 'Output & Display Options' })).toBeVisible();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(methods.get(saved.methodId)).toEqual(saved);
  });

  it('opens Scan baseline settings from navigation or an issue and clears both switches in energy mode as one edit', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'New method' }));
    const create = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.clear(create.getByRole('textbox', { name: 'Method name' }));
    await user.type(create.getByRole('textbox', { name: 'Method name' }), '基线设置草稿');
    await user.click(create.getByRole('button', { name: 'Create and open editor' }));
    const editor = within(await screen.findByRole('tabpanel', { name: /基线设置草稿/u }));
    const button = (name: string) => editor.getByRole('button', { name });
    const full = () => editor.getByRole('checkbox', { name: '100%T / 0A Baseline Correction' });
    const dark = () => editor.getByRole('checkbox', { name: '0%T Dark Baseline Correction' });
    await user.click(button('Data Collection'));
    expect(editor.queryByRole('checkbox', { name: '0%T Dark Baseline Correction' })).not.toBeInTheDocument();

    vi.mocked(api.validate).mockResolvedValue({
      isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [{ field: 'use0Baseline', severity: 'error', code: 'InvalidDarkBaseline', message: '检查暗基线设置。' }],
    });
    await user.click(button('Validate'));
    await user.click(await editor.findByRole('button', { name: /检查暗基线设置。/ }));
    expect(button('Corrections')).toHaveAttribute('aria-current', 'page');
    expect(button('Corrections')).toHaveAccessibleDescription('1 validation issue(s)');
    expect(dark()).toHaveFocus();
    expect(editor.queryByText(/not yet used during execution/u)).not.toBeInTheDocument();

    await user.click(full());
    await user.click(dark());
    expect(full()).toBeChecked();
    expect(dark()).toBeChecked();
    await user.click(button('Data Collection'));
    await user.click(editor.getByRole('button', { name: 'E2' }));
    expect(editor.getByText(/E2 disables baseline corrections and AutoZero\./u)).toBeVisible();
    await user.click(button('Corrections'));
    expect(full()).toBeDisabled();
    expect(dark()).toBeDisabled();
    expect(full()).not.toBeChecked();
    expect(dark()).not.toBeChecked();
    expect(editor.getByText(/Energy mode \(E2\) disables baseline corrections\./u)).toBeVisible();
    await user.click(button('Undo'));
    expect(full()).toBeEnabled();
    expect(dark()).toBeEnabled();
    expect(full()).toBeChecked();
    expect(dark()).toBeChecked();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(button('Save draft'));
    const saved = vi.mocked(api.create).mock.calls[0]?.[0].configuration;
    expect(saved).toMatchObject({ use100Baseline: true, use0Baseline: true });
  }, 20_000);

  it('appends one grouped draft row and keeps one Undo/Redo without writing until Save Draft', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '样品组草稿');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));
    const panel = await screen.findByRole('tabpanel', { name: /样品组草稿/u });
    const editor = within(panel);
    await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
    const command = (name: string) => editor.getByRole('button', { name });
    const rows = () => Array.from(panel.querySelectorAll('[role="row"][row-id]'), row => row.getAttribute('row-id'));
    const append = () => editor.queryByRole('button', { name: 'Add row to group' });
    expect(append()).not.toBeInTheDocument();
    expect(editor.queryByRole('button', { name: 'Add custom column' })).not.toBeInTheDocument();
    await user.click(command('Add Row'));
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect(editor.getByRole('textbox', { name: 'Samples' })).toHaveValue('1');
    await user.click(command('Duplicate'));
    await waitFor(() => expect(rows()).toHaveLength(2));
    const expanded = rows();
    expect(editor.getByRole('textbox', { name: 'Samples' })).toHaveValue('2');
    await user.click(command('Undo'));
    await waitFor(() => expect(rows()).toHaveLength(1));
    await user.click(command('Redo'));
    await waitFor(() => expect(rows()).toEqual(expanded));
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(command('Save draft'));
    await waitFor(() => expect(api.create).toHaveBeenCalledTimes(1));
    const saved = vi.mocked(api.create).mock.calls[0]?.[0].configuration.sampleTemplate?.rows;
    expect(saved?.map(row => row.id)).toEqual(expanded);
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
      await user.click(screen.getByRole('button', { name: openLibrary }));
      await user.click(await screen.findByRole('button', { name: 'New method' }));
      const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
      await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
      await user.type(dialog.getByRole('textbox', { name: 'Method name' }), name);
      await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));
      const editor = within(await screen.findByRole('tabpanel', { name: new RegExp(name, 'u') }));
      await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
      return editor;
    };
    const editor = await open('Dock Alpha');
    const dock = within(editor.getByRole('complementary', { name: 'Method inspector' }));
    expect(editor.queryByRole('complementary', { name: 'Selected Sample Inspector' })).not.toBeInTheDocument();
    const issues = () => dock.getByRole('tab', { name: /^Issues/u });
    const inspect = () => dock.getByRole('tab', { name: 'Inspector' });
    const sampleName = () => dock.getByRole('textbox', { name: 'Sample ID' });
    const preview = () => dock.getByRole('tab', { name: 'Preview' });
    expect(preview()).toHaveAttribute('aria-selected', 'true');
    const previewPanel = within(dock.getByRole('tabpanel', { name: 'Preview' }));
    expect(previewPanel.getByText('Sequence')).toBeVisible();
    expect(previewPanel.getByText('Total rows')).toBeVisible();
    expect(dock.queryByRole('textbox', { name: 'Sample ID' })).not.toBeInTheDocument();
    expect(api.validate).not.toHaveBeenCalled();

    await user.click(inspect());
    expect(dock.getByText('No sample selected')).toBeVisible();
    await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
    expect(inspect()).toHaveAttribute('aria-selected', 'true');
    await user.click(editor.getByRole('button', { name: 'General' }));
    expect(dock.getByRole('tab', { name: 'Preview' })).toBeVisible();
    expect(dock.getByRole('tab', { name: 'SOP' })).toBeVisible();
    await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
    expect(preview()).toHaveAttribute('aria-selected', 'true');

    await user.click(editor.getByRole('button', { name: 'Add Row' }));
    expect(dock.queryByRole('textbox', { name: 'Sample ID' })).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: 'Inspector' }));
    expect(inspect()).toHaveAttribute('aria-selected', 'true');
    fireEvent.change(sampleName(), { target: { value: 'Alpha first' } });
    await user.click(editor.getByRole('button', { name: 'Add Row' }));
    fireEvent.change(sampleName(), { target: { value: 'Alpha second' } });

    await user.click(editor.getByRole('button', { name: 'Validate' }));
    await waitFor(() => expect(issues()).toHaveAttribute('aria-selected', 'true'));
    expect(dock.queryByRole('textbox', { name: 'Sample ID' })).not.toBeInTheDocument();
    const issue = () => dock.getByRole('button', { name: /请检查第一个样品的名称。/ });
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
    const otherDock = within(other.getByRole('complementary', { name: 'Method inspector' }));
    await user.click(other.getByRole('button', { name: 'Inspector' }));
    expect(otherDock.getByText('No sample selected')).toBeVisible();
    expect(otherDock.queryByRole('textbox', { name: 'Sample ID' })).not.toBeInTheDocument();
    const alphaTab = screen.getByRole('tab', { name: /Dock Alpha/u });
    await user.click(alphaTab);
    expect(sampleName()).toHaveValue('Alpha first');
    expect(sampleName()).not.toHaveFocus();

    expect(editor.queryByRole('button', { name: 'Add custom column' })).not.toBeInTheDocument();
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

    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open Quant sample preview' }));
    const editor = within(await screen.findByRole('tabpanel', { name }));
    await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
    const dock = within(editor.getByRole('complementary', { name: 'Method inspector' }));
    const preview = within(dock.getByRole('tabpanel', { name: 'Preview' }));
    expect(preview.getByText('Sequence')).toBeVisible();
    expect(preview.getByText('Total rows')).toBeVisible();
    expect(preview.getByText('Excluded')).toBeVisible();
    expect(preview.queryByRole('img')).not.toBeInTheDocument();

    await user.click(dock.getByRole('tab', { name: 'Inspector' }));
    expect(dock.getByText('No sample selected')).toBeVisible();
    await user.click(dock.getByRole('tab', { name: 'Preview' }));
    expect(preview.getByText('Sequence')).toBeVisible();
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
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open Inline sample Save' }));
    const panel = await screen.findByRole('tabpanel', { name: 'Inline sample Save' });
    const editor = within(panel);
    await user.click(editor.getByRole('button', { name: /^Sample Info/ }));
    const save = () => editor.getByRole('button', { name: 'Save draft' });
    const nativeCell = () => panel.querySelector<HTMLElement>(`[row-id="${row.id}"] [role="gridcell"][col-id="sampleId"]`)!;
    await waitFor(() => expect(nativeCell()).toBeInTheDocument());
    const start = async () => {
      await user.click(nativeCell());
      return await editor.findByRole('textbox', { name: 'Input Editor' });
    };

    expect(save()).toBeDisabled();
    await start();
    await waitFor(() => expect(save()).toBeEnabled());
    expect(editor.queryByText('Unsaved changes')).not.toBeInTheDocument();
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
    expect(editor.queryByText('Unsaved changes')).not.toBeInTheDocument();
    expect(methods.get(created.methodId)?.configuration.sampleTemplate?.rows[0]?.sampleId).toBe('Old sample');
    await user.click(save());
    await waitFor(() => expect(api.saveDraft).toHaveBeenCalledTimes(1));
    expect(methods.get(created.methodId)?.configuration.sampleTemplate?.rows[0]).toEqual({ ...row, sampleId: 'Saved from native grid' });
    await waitFor(() => expect(save()).toBeDisabled());
  }, 20_000);


  it('shows active temperature first and opens the exact accessory pane from Issues', async () => {
    const user = userEvent.setup();
    const model = 'Lambda 365+';
    const accessories = changePeltier({}, { ...defaultPeltier('PTCK'), enabled: true, targetTemperatureC: -4 },
      { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] }, [5, 8]);
    const referenceAcquisition = { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340 };
    const routine: ScanMethodDetail = {
      methodId: 'compact-routine', methodCode: 'M-001', name: 'Compact Routine', description: null,
      methodType: 'Scan', acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: true,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      createdAtUtc: '2026-12-20T01:00:00Z', updatedAtUtc: '2026-12-20T01:00:00Z',
      peltierDecimalText: peltierTextForSettings(accessories.peltier),
      configuration: { methodType: 'Scan', schemaVersion: 1, instrumentModel: model, referenceAcquisition,
        accessories },
    };
    const { api } = createFakeMethodServer([routine]);
    api.getReferenceScanProfile = vi.fn(async () => ({
      targetModel: model, defaults: referenceAcquisition, speeds: [], slits: [2],
      minLampSwitchWavelengthNm: 280, maxLampSwitchWavelengthNm: 450, linearCellChangerSlotCounts: [8],
      referenceTemperature: { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] },
    }));
    vi.mocked(api.validate).mockResolvedValue({
      isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [{ field: 'configuration.accessories.peltier.targetTemperatureC', severity: 'error',
        code: 'InvalidPeltier', message: '检查 PTCK 目标温度。' }],
    });
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open Compact Routine' }));
    const editor = within(await screen.findByRole('tabpanel', { name: /Compact Routine/u }));
    await user.click(await editor.findByRole('button', { name: /^Accessories/ }));
    const menu = within(editor.getByRole('group', { name: 'Accessory selection' }));
    const temperature = () => editor.getByRole('textbox', { name: 'Target Temperature' });
    expect(menu.getByRole('button', { name: /Cell Changer/i })).toHaveAttribute('aria-pressed', 'true');
    await user.click(menu.getByRole('button', { name: /Peltier/i }));
    expect(menu.getByRole('button', { name: /Peltier/i })).toHaveAttribute('aria-pressed', 'true');
    expect(temperature()).toHaveValue('-4');
    expect(editor.queryByRole('combobox', { name: 'Cell Changer Model' })).not.toBeInTheDocument();
    fireEvent.change(temperature(), { target: { value: '-3' } });
    await user.click(menu.getByRole('button', { name: /Cell Changer/i }));
    expect(editor.getByRole('heading', { level: 3, name: 'Cell Changer' })).toBeVisible();
    expect(editor.queryByRole('textbox', { name: 'Target Temperature' })).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: 'Validate' }));
    const issue = await editor.findByRole('button', { name: /检查 PTCK 目标温度。/ });
    await user.click(issue);
    await waitFor(() => expect(temperature()).toHaveFocus());
    expect(temperature()).toHaveValue('-3');
    await user.click(issue);
    expect(temperature()).toHaveFocus();
    await user.click(editor.getByRole('button', { name: 'Undo' }));
    expect(temperature()).toHaveValue('-4');
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  }, 15000);

  it('undoes the holder and remapped physical sample slots together and retains dormant assignments on save', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(within(screen.getByRole('navigation', { name: 'Workbench activity bar' })).getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '池架方法');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));
    const editor = () => within(screen.getByRole('tabpanel', { name: /池架方法/u }));
    const command = async (name: string) => user.click(await editor().findByRole('button', { name }));

    await command(/^Sample Info/ as unknown as string);
    await command('Add Row');
    await command('Add Row');
    await command(/^Accessories/ as unknown as string);
    expect(editor().queryByRole('button', { name: /Peltier/u })).not.toBeInTheDocument();
    await user.click(editor().getByRole('switch', { name: 'Enable Cell Changer' }));
    expect(editor().getByRole('combobox', { name: 'Cell Changer Model' })).toHaveAttribute('aria-disabled', 'true');
    expect(editor().getByRole('combobox', { name: 'Cell Changer Model' })).toHaveTextContent('8+1');
    await user.click(editor().getByRole('button', { name: 'Cell 1' }));
    expect(editor().getByRole('button', { name: 'Cell 1' })).toHaveAttribute('aria-pressed', 'false');
    await command('Undo');
    expect(editor().getByRole('button', { name: 'Cell 1' })).toHaveAttribute('aria-pressed', 'true');
    await command('Undo');
    expect(editor().getByRole('switch', { name: 'Enable Cell Changer' })).not.toBeChecked();
    await command('Redo');
    await command('Redo');
    expect(editor().getByRole('button', { name: 'Cell 1' })).toHaveAttribute('aria-pressed', 'false');
    await user.click(editor().getByRole('switch', { name: 'Enable Cell Changer' }));
    await command(/^Sample Info/ as unknown as string);
    await command('Save draft');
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
    await user.click(within(screen.getByRole('navigation', { name: 'Workbench activity bar' })).getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByText('区域', { exact: true }));
    await user.click(screen.getByText('质控', { exact: true }));
    expect(screen.getByRole('tree', { name: 'Method library folder tree' })).toBeInTheDocument();
    expect(screen.getByRole('separator', { name: 'Resize folder tree and method list' })).toBeInTheDocument();
    await user.click(within(screen.getByRole('tree')).getByText('All methods'));
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(dialog.getByRole('status')).toHaveTextContent('Method library / 区域 / 质控');
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '嵌套目录方法');
    await user.type(dialog.getByRole('textbox', { name: 'Filter folder path' }), '不存在');
    expect(dialog.getByText('No matching folders.')).toBeInTheDocument();
    expect(dialog.getByRole('status')).toHaveTextContent('Method library / 区域 / 质控');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));
    expect(api.create).not.toHaveBeenCalled();
    const editor = within(screen.getAllByRole('tabpanel')[0]!);
    await user.click(await editor.findByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({ folderId: 'qc' }), expect.any(Function)));
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    expect(await screen.findByRole('button', { name: 'Open 嵌套目录方法' })).toBeInTheDocument();
    const row = screen.getByRole('button', { name: 'Open 嵌套目录方法' }).closest('[role="row"]') as HTMLElement;
    within(row).getAllByRole('gridcell')[1]!.focus();
    await user.keyboard(' ');
    const details = () => within(screen.getByLabelText('Method details'));
    expect(details().getByRole('heading', { name: '嵌套目录方法' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close details' }));
    expect(screen.queryByLabelText('Method details')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Details' }));
    expect(details().getByRole('heading', { name: '嵌套目录方法' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Favorite 嵌套目录方法' }));
    expect(screen.getByRole('button', { name: 'Remove favorite 嵌套目录方法' })).toHaveAttribute('aria-pressed', 'true');
    await user.click(screen.getByText('Method folders', { exact: true }));
    expect(await details().findByText('No method selected')).toBeInTheDocument();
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

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));

    // Load error with retry
    expect(await screen.findByText(/Failed to load method library/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Retry' }));

    // Empty library
    expect(await screen.findByText(/No methods yet/)).toBeInTheDocument();

    // Closing the dialog must not create a draft.
    await user.click(screen.getByRole('button', { name: 'New method' }));
    let dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(dialog.getAllByRole('radio')).toHaveLength(6);
    expect(dialog.queryByLabelText('Instrument model')).not.toBeInTheDocument();
    expect(dialog.getByRole('textbox', { name: 'Method name' })).toHaveValue('New_Scan');
    expect(dialog.getByRole('button', { name: 'Create and open editor' })).toBeEnabled();
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
    expect(api.create).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'New method' }));
    dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(dialog.getByRole('radio', { name: 'Scanning Quant' })).toBeEnabled();
    expect(dialog.getByRole('radio', { name: 'Time Drive' })).toBeEnabled();
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '首个扫描');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));

    await screen.findByRole('heading', { name: /首个扫描/ });
    const editor = within(screen.getAllByRole('tabpanel')[0]!);
    const methodType = await editor.findByRole('textbox', { name: 'Method type' });
    // The method is persisted only on the first draft save.
    expect(api.create).not.toHaveBeenCalled();
    expect(editor.queryByText('M-001')).not.toBeInTheDocument();
    await user.click(editor.getByRole('button', { name: 'Validate' }));
    expect(api.validate).toHaveBeenCalledWith('', expect.objectContaining({ configuration: expect.objectContaining({ methodType: 'Scan' }) }));
    expect(api.create).not.toHaveBeenCalled();
    expect(methodType).toHaveValue('Scan');
    expect(methodType).toHaveAttribute('readonly');
    expect(editor.getByRole('textbox', { name: 'Instrument model' })).toHaveValue('Lambda 35 Peak');
    expect(editor.getByRole('textbox', { name: 'Instrument model' })).toHaveAttribute('readonly');
    await user.click(editor.getByRole('button', { name: 'Save draft' }));
    await editor.findByRole('button', { name: 'Lock (ES)' });
    expect(editor.queryByRole('textbox', { name: 'Method Code' })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '首个扫描' })).toBeVisible();
    expect(api.create).toHaveBeenCalledTimes(1);
    expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      name: '首个扫描', configuration: expect.objectContaining({ methodType: 'Scan' }),
    }), expect.any(Function));
    expect(editor.getByRole('button', { name: 'Validate' })).toBeEnabled();
    await user.click(editor.getByRole('button', { name: 'Data Collection' }));
    expect(editor.getByRole('heading', { name: 'Data Collection' })).toBeInTheDocument();
    expect(editor.getByRole('heading', { name: /01.*Measurement/ })).toBeInTheDocument();
    expect(editor.getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('600');
    expect(editor.getByRole('group', { name: 'Ordinate Mode' })).toBeInTheDocument();
    expect(editor.getByRole('heading', { name: /02.*Acquisition/ })).toBeInTheDocument();
    expect(editor.getByRole('combobox', { name: 'Scan Speed' })).toBeInTheDocument();
    expect(editor.getByRole('combobox', { name: 'Slit Width' })).toBeInTheDocument();
    expect(editor.getByRole('heading', { name: /03.*Light Source/ })).toBeInTheDocument();
    expect(editor.getByRole('textbox', { name: 'Lamp Changeover Wavelength' })).toHaveValue('340');
    expect(editor.getByRole('heading', { name: /04.*Cycles/ })).toBeInTheDocument();
    expect(editor.getByRole('textbox', { name: 'Cycle Count' })).toHaveValue('1');
    expect(editor.getByRole('group', { name: 'Scan estimate' })).toHaveTextContent('Est. Points: —');

    // Switch back to Method Library tab and create second method
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    expect(within(await screen.findByRole('grid', { name: 'Method library list' })).getByText('Scan')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'New method' }));
    dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(dialog.getByRole('radio', { name: 'Scan' })).toBeChecked();
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '波长扫描');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));
    await user.click(within(screen.getAllByRole('tabpanel')[0]!).getByRole('button', { name: 'Save draft' }));
    await within(screen.getAllByRole('tabpanel')[0]!).findByRole('button', { name: 'Lock (ES)' });
    expect(screen.getByRole('heading', { name: '波长扫描' })).toBeVisible();

    // Reopening a method saved from a new tab focuses that tab instead of duplicating it.
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    await user.click(await screen.findByRole('button', { name: /Open.*首个扫描/ }));
    expect(screen.getAllByRole('tab', { name: /首个扫描/ })).toHaveLength(1);

    // Search by code and no-match
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    const libraryPanel = () => screen.getAllByRole('tabpanel')[0]!;
    const search = within(libraryPanel()).getByRole('textbox', { name: 'Search methods' });
    search.focus();
    await user.keyboard('M-002');
    expect(search).toHaveValue('M-002');
    await waitFor(() => {
      const table = within(libraryPanel()).getByRole('grid', { name: 'Method library list' });
      expect(within(table).getByText('M-002')).toBeInTheDocument();
      expect(within(table).queryByText('M-001')).not.toBeInTheDocument();
    });

    await user.clear(search);
    await user.keyboard('不存在的方法');
    expect(await within(libraryPanel()).findByText(/No matching methods found/)).toBeInTheDocument();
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

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const tabs = within(screen.getByRole('tablist', { name: 'Workbench documents' }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    const wave = () => within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' });
    const tabA = () => tabs.getByRole('tab', { name: '方法甲' });
    const tabB = () => tabs.getByRole('tab', { name: '方法乙' });
    const saveActive = () => within(activePanel()).getByRole('button', { name: 'Save draft' });

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    await user.clear(wave());
    await user.type(wave(), '750.');

    // Save B while A has an incomplete decimal, then return to A's field.
    await user.click(tabs.getByRole('tab', { name: libraryTitle }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Open 方法乙' }));
    await within(activePanel()).findByDisplayValue('方法乙');
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    expect(wave()).toHaveValue('600');
    fireEvent.change(wave(), { target: { value: '725' } });
    await user.click(saveActive());
    await within(activePanel()).findByText(/Draft saved/);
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
    await user.click(tabs.getByRole('tab', { name: libraryTitle }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Open 方法甲' }));
    expect(tabs.getAllByRole('tab', { name: '方法甲' })).toHaveLength(1);
    // The library inspector also queries method detail; the editor identity and raw value are the contract.
    expect(tabA()).toBe(originalTab);
    expect(wave()).toHaveValue('750.');
    expect(wave()).toHaveFocus();

    // Reselecting the already active A from the overflow popover restores its field
    // after the modal focus trap has gone away, rather than focusing the popup button.
    await user.click(screen.getByRole('button', { name: 'All open tabs' }));
    const openTabs = screen.getByRole('dialog', { name: 'All open tabs' });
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
    await within(activePanel()).findByText(/Working copy differs from the saved version/);
    expect(wave()).toHaveValue('755');
    expect(tabA().closest('.wb-tab')).toHaveAttribute('data-dirty', 'true');

    // Speed-interval mismatch -> validate -> field error; then edit invalidates validation
    await user.click(within(activePanel()).getByRole('combobox', { name: 'Scan Speed' }));
    await user.click(screen.getByRole('option', { name: '8 · 960 nm/min' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Data Interval' }), { target: { value: '0.2' } });
    await user.click(within(activePanel()).getByRole('button', { name: 'Validate' }));
    const intervalField = within(activePanel()).getByRole('textbox', { name: 'Data Interval' });
    await waitFor(() => {
      expect(intervalField).toHaveAttribute('aria-invalid', 'true');
      expect(intervalField).toHaveAccessibleDescription(/960 nm\/min/);
    });
    expect(within(activePanel()).getByRole('status', { name: /Cannot run new scan/ })).toBeInTheDocument();

    await user.click(within(activePanel()).getByRole('button', { name: 'General' }));
    expect(within(activePanel()).getByRole('textbox', { name: 'Instrument model' })).toHaveAttribute('readonly');
    await user.click(within(activePanel()).getByRole('button', { name: /在 960 nm\/min 速度下/ }));
    const focusedInterval = within(activePanel()).getByRole('textbox', { name: 'Data Interval' });
    expect(focusedInterval).toHaveFocus();
    fireEvent.change(focusedInterval, { target: { value: '0.5' } });
    expect(focusedInterval).not.toHaveAttribute('aria-invalid');

    const lampSwitch = within(activePanel()).getByRole('textbox', { name: 'Lamp Changeover Wavelength' });
    const uvLamp = within(activePanel()).getByRole('switch', { name: 'UV Lamp (Deuterium)' });
    fireEvent.change(lampSwitch, { target: { value: '350' } });
    await user.click(uvLamp);
    expect(lampSwitch).toBeDisabled();
    expect(lampSwitch).toBeDisabled();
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

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');

    // Explicit publish V1 (now located in Version history)
    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Publish' }));
    const dialog1 = await screen.findByRole('dialog', { name: 'Confirm method revision publication' });
    await user.click(within(dialog1).getByRole('button', { name: 'Confirm publish' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(activePanel()).findByText(/published revision V1/i);

    // Already-published unchanged draft MUST disable Publish and show concise published status
    expect(within(activePanel()).getByRole('button', { name: 'Publish' })).toBeDisabled();
    expect(within(activePanel()).queryByText(/编辑方法名称与可选说明/)).not.toBeInTheDocument();

    // Edit to single-lamp mode + 700 nm -> save -> publish V2
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    expect(within(activePanel()).queryByText(/选择测量量值/)).not.toBeInTheDocument();
    expect(within(activePanel()).queryByText(/Phoenix 速度码对应的物理扫描速度/)).not.toBeInTheDocument();
    expect(within(activePanel()).queryByText(/Lambda 35 Peak 支持/)).not.toBeInTheDocument();
    await user.click(within(activePanel()).getByRole('switch', { name: 'UV Lamp (Deuterium)' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '700' } });
    await user.click(within(activePanel()).getByRole('button', { name: 'Save draft' }));
    await within(activePanel()).findByText(/Draft saved/);
    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    expect(within(activePanel()).getByRole('button', { name: 'Publish' })).toBeEnabled();
    await user.click(within(activePanel()).getByRole('button', { name: 'Publish' }));
    const dialog2 = await screen.findByRole('dialog', { name: 'Confirm method revision publication' });
    await user.click(within(dialog2).getByRole('button', { name: 'Confirm publish' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await within(activePanel()).findByText(/published revision V2/i);

    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    await user.click(within(activePanel()).getByRole('button', { name: 'View read-only revision V2' }));
    expect(await within(activePanel()).findByRole('row', { name: /Configured lamp switch wavelength.*340 nm/i })).toBeInTheDocument();
    expect(within(activePanel()).getByRole('row', { name: /Inactive \(single-lamp mode\)/i })).toBeInTheDocument();

    // Return to the editor's history and select immutable V1.
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    await user.click(within(activePanel()).getByRole('button', { name: 'View read-only revision V1' }));
    expect(await within(activePanel()).findByText(/Read-only revision/i)).toBeInTheDocument();
    expect(within(activePanel()).getByText('750 nm')).toBeInTheDocument();
    expect(within(activePanel()).getByText(/987.5 nm\/min/)).toBeInTheDocument();
    expect(within(activePanel()).getByText('fixture-frozen-capabilities')).toBeInTheDocument();
    expect(within(activePanel()).getByText('fixture-operator')).toBeInTheDocument();
    expect(within(activePanel()).queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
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
    const saveAs = () => screen.queryByRole('dialog', { name: 'Save method as copy' });

    await user.click(screen.getByRole('button', { name: openLibrary }));
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    await user.click(await active().findByRole('button', { name: 'Open ' + name }));
    await user.click(active().getByRole('button', { name: 'Data Collection' }));
    const wavelength = active().getByRole('textbox', { name: 'Start Wavelength' });
    wavelength.focus();
    fireEvent.change(wavelength, { target: { value: '620.' } });

    await shiftSave();
    const copy = within(await screen.findByRole('dialog', { name: 'Save method as copy' }));
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    const copyName = copy.getByRole('textbox', { name: 'New method name' });
    fireEvent.change(copyName, { target: { value: 'Keep typed copy name' } });
    copyName.focus();
    await user.keyboard('{Meta>}{Shift>}s{/Shift}{/Meta}');
    await user.keyboard('{Control>}s{/Control}');
    expect(screen.getAllByRole('dialog')).toHaveLength(1);
    expect(copyName).toHaveValue('Keep typed copy name');
    expect(api.saveDraft).not.toHaveBeenCalled();
    await user.click(copy.getByRole('button', { name: 'Save independent copy' }));
    expect(await copy.findByText('Start wavelength must be a valid number.')).toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
    await user.click(copy.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(saveAs()).not.toBeInTheDocument());
    expect(wavelength).toHaveValue('620.');

    fireEvent.change(wavelength, { target: { value: '620' } });
    wavelength.focus();
    await user.keyboard('{Control>}s{/Control}');
    expect(await active().findByText(/Draft saved/)).toBeInTheDocument();
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
    await user.keyboard('{Meta>}{Shift>}s{/Shift}{/Meta}');
    const metaCopy = within(await screen.findByRole('dialog', { name: 'Save method as copy' }));
    await user.click(metaCopy.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(saveAs()).not.toBeInTheDocument());

    await user.click(active().getByRole('button', { name: /^Sample Info/ }));
    await user.click(active().getByRole('button', { name: 'Format Table' }));
    expect(active().getByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    expect(active().getByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    await user.click(active().getByRole('button', { name: 'Cancel' }));

    await user.click(active().getByRole('button', { name: /^Version history/ }));
    await user.click(active().getByRole('button', { name: 'Publish' }));
    const publish = within(await screen.findByRole('dialog', { name: 'Confirm method revision publication' }));
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    await user.click(publish.getByRole('button', { name: 'Confirm publish' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(active().getByRole('button', { name: /^Version history/ }));
    await user.click(await active().findByRole('button', { name: 'View read-only revision V1' }));
    await active().findByText(/frozen read-only copy/);
    await shiftSave();
    expect(saveAs()).not.toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
  }, 20_000);

  it('reserves F5 while a background method has unsaved input, but not for a clean Library', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    const active = () => within(screen.getAllByRole('tabpanel')[0]!);
    const library = () => screen.getByRole('tab', { name: libraryTitle });
    const method = () => screen.getByRole('tab', { name: /^F5 草稿$/u });
    const wavelength = () => active().getByRole('textbox', { name: 'Start Wavelength' });
    const f5 = () => fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F5', cancelable: true });
    await user.click(screen.getByRole('button', { name: openLibrary }));
    expect(f5()).toBe(true);
    await user.click(await active().findByRole('button', { name: 'New method' }));
    const create = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.clear(create.getByRole('textbox', { name: 'Method name' }));
    await user.type(create.getByRole('textbox', { name: 'Method name' }), 'F5 草稿');
    await user.click(create.getByRole('button', { name: 'Create and open editor' }));
    await user.click(await active().findByRole('button', { name: 'Save draft' }));
    expect(await active().findByText(/Draft saved/)).toBeInTheDocument();
    await user.click(active().getByRole('button', { name: 'Data Collection' }));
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
    const active = () => within(screen.getAllByRole('tabpanel')[0]!);
    const scanField = () => active().getByRole('textbox', { name: 'Start Wavelength' });
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await active().findByRole('button', { name: 'New method' }));
    const create = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.clear(create.getByRole('textbox', { name: 'Method name' }));
    await user.type(create.getByRole('textbox', { name: 'Method name' }), '校验路径');
    await user.click(create.getByRole('button', { name: 'Create and open editor' }));
    await user.click(await active().findByRole('button', { name: 'Data Collection' }));
    scanField().focus();
    fireEvent.change(scanField(), { target: { value: '712.' } });
    const inspector = () => within(active().getByRole('complementary', { name: 'Method inspector' }));
    expect(inspector().getByRole('tab', { name: 'Issues (1)' })).toBeInTheDocument();
    expect(active().getByRole('button', { name: 'Data Collection' })).toHaveAccessibleDescription('1 validation issue(s)');

    // A focused text input owns native undo; document history runs only outside it.
    const textUndo = fireEvent.keyDown(scanField(), { key: 'z', ctrlKey: true });
    expect(textUndo).toBe(true);
    expect(scanField()).toHaveValue('712.');
    await user.keyboard('{Control>}s{/Control}');
    expect(scanField()).toHaveValue('712.');
    expect(api.create).not.toHaveBeenCalled();
    expect(scanField()).toHaveAccessibleDescription(/Start wavelength must be a valid number/);

    await user.click(active().getByRole('button', { name: 'Save draft' }));
    expect(api.create).not.toHaveBeenCalled();
    await user.click(active().getByRole('button', { name: 'General' }));
    await user.click(inspector().getByRole('tab', { name: 'Issues (1)' }));
    await user.click(inspector().getByRole('button', { name: /Start wavelength must be a valid number\./ }));
    expect(scanField()).toHaveFocus();
    expect(scanField()).toHaveValue('712.');

    const close = screen.getByRole('button', { name: 'Close 校验路径' });
    await user.click(close);
    const modal = within(await screen.findByRole('dialog', { name: /Save draft for 校验路径/ }));
    modal.getByRole('button', { name: 'Cancel close' }).focus();
    await user.keyboard('{Control>}zs{/Control}');
    expect(api.create).not.toHaveBeenCalled();
    await user.click(modal.getByRole('button', { name: 'Save & close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(api.create).not.toHaveBeenCalled();
    expect(scanField()).toHaveValue('712.');

    await user.click(active().getByRole('button', { name: 'Undo' }));
    expect(scanField()).toHaveValue('600');
    expect(inspector().getByRole('tab', { name: 'Issues (0)' })).toBeInTheDocument();
    await user.keyboard('{Control>}{Shift>}z{/Shift}{/Control}');
    expect(scanField()).toHaveValue('712.');
    expect(inspector().getByRole('tab', { name: 'Issues (1)' })).toBeInTheDocument();
    const lamp = active().getByRole('switch', { name: 'UV Lamp (Deuterium)' });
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
    expect(active().getByRole('button', { name: 'Data Collection' })).not.toHaveAttribute('aria-description');
    expect(active().getByRole('button', { name: 'General' })).not.toHaveAttribute('aria-description');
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

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '750' } });

    // Close dirty tab -> notice visible -> Cancel restores focus and preserves edit
    const closeBtn = screen.getByRole('button', { name: 'Close 方法甲' });
    await user.click(closeBtn);
    const dirtyDialog = await screen.findByRole('dialog');
    expect(within(dirtyDialog).getByText(/Saving stores the current draft only; it does not publish a revision or start acquisition/)).toBeInTheDocument();
    expect(within(dirtyDialog).getByText(/Closing this tab does not stop active acquisitions or workflow runs/)).toBeInTheDocument();
    await user.click(within(dirtyDialog).getByRole('button', { name: 'Cancel close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Close 方法甲' })).toHaveFocus());
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('750');

    // Close dirty tab with validation/network save failure -> tab remains open and dirty with error
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '0x258' } });
    await user.click(screen.getByRole('button', { name: 'Close 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Save & close' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('tab', { name: '方法甲' })).toBeInTheDocument();
    const startFieldAfterError = within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' });
    expect(startFieldAfterError).toHaveValue('0x258');
    expect(startFieldAfterError).toHaveAccessibleDescription(/Start wavelength must be a valid number/);

    // Fix number, then simulate concurrent update on server so Save & Close hits 409 conflict
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '780' } });
    methods.set('m1', {
      ...m1,
      draftVersion: 2,
      name: '方法甲-服务端更新',
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, endWavelengthNm: 320 }),
    });

    await user.click(screen.getByRole('button', { name: 'Close 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Save & close' }));

    // Tab stays open & dirty, Version Conflict Dialog opens automatically
    const conflictDialog = await screen.findByRole('dialog', { name: /Save conflict/ });
    expect(screen.getByRole('tab', { name: '方法甲', hidden: true })).toBeInTheDocument();
    expect(within(conflictDialog).getByText('Server latest (v2)')).toBeInTheDocument();
    await user.click(within(conflictDialog).getByRole('button', { name: 'Cancel and keep' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('tab', { name: '方法甲' })).toBeInTheDocument();

    // Discard changes closes tab without saving
    await user.click(screen.getByRole('button', { name: 'Close 方法甲' }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Discard changes' }));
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

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 基准方法' }));
    await within(activePanel()).findByDisplayValue('基准方法');

    // Local working copy edits
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '750' } });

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
    const saveBtn = within(activePanel()).getByRole('button', { name: 'Save draft' });
    await user.click(saveBtn);

    const dialog = await screen.findByRole('dialog', { name: /Save conflict/ });
    const diffTable = within(dialog).getByRole('table', { name: 'Version conflict field comparison' });
    expect(within(diffTable).getByText('Method name')).toBeInTheDocument();
    expect(within(diffTable).getByText('Description')).toBeInTheDocument();
    expect(within(diffTable).getByText('Start wavelength')).toBeInTheDocument();
    expect(within(diffTable).getByText('End wavelength')).toBeInTheDocument();
    expect(within(diffTable).getByText('Data interval')).toBeInTheDocument();
    expect(within(diffTable).getByText('Scan speed')).toBeInTheDocument();
    expect(within(diffTable).getByText('Measurement mode')).toBeInTheDocument();
    expect(within(diffTable).getByText('Slit bandwidth')).toBeInTheDocument();
    expect(within(diffTable).getByText('UV lamp')).toBeInTheDocument();
    expect(within(diffTable).getByText('Visible lamp')).toBeInTheDocument();
    expect(within(diffTable).getByText('Lamp switch wavelength')).toBeInTheDocument();
    expect(within(diffTable).getByText('750 nm')).toBeInTheDocument();
    expect(within(diffTable).getByText('350 nm')).toBeInTheDocument();
    expect(within(diffTable).getByText('基准方法-服务端V2草稿')).toBeInTheDocument();

    // 1) Cancel & keep -> closes dialog, restores focus to Save button, preserves working copy
    await user.click(within(dialog).getByRole('button', { name: 'Cancel and keep' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(within(activePanel()).getByRole('button', { name: 'Save draft' })).toHaveFocus());
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('750');

    // Reopen conflict dialog -> 2) Save as new draft creates M-002 and keeps M-001 + V1 intact
    await user.click(within(activePanel()).getByRole('button', { name: 'Save draft' }));
    const dialogForSaveAs = await screen.findByRole('dialog', { name: /Save conflict/ });
    await user.click(within(dialogForSaveAs).getByRole('button', { name: 'Save as new draft' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    // New tab opened for M-002 with working copy 750 nm
    await within(activePanel()).findByRole('heading', { name: '基准方法 (Copy)' });
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('750');

    // Method Library lists M-002 and M-001 (with V1 intact)
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    const libTable = await within(activePanel()).findByRole('grid', { name: 'Method library list' });
    expect(within(libTable).getAllByRole('row')).toHaveLength(3);
    const librarySearch = within(activePanel()).getByRole('textbox', { name: 'Search methods' });
    librarySearch.focus();
    await user.keyboard('M-002');
    const resultsTable = () => within(within(activePanel()).getByRole('grid', { name: 'Method library list' }));
    await waitFor(() => expect(resultsTable().getByText('M-002')).toBeInTheDocument());
    await user.clear(librarySearch);
    librarySearch.focus();
    await user.keyboard('M-001');
    await waitFor(() => expect(resultsTable().getByText('M-001')).toBeInTheDocument());

    // 3) Confirmed reload on M-001 requires explicit second confirmation before overwriting
    await user.click(screen.getByRole('tab', { name: '基准方法-服务端V2草稿' }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '790' } });
    methods.set('m1', {
      ...methods.get('m1')!,
      draftVersion: 3,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 680, endWavelengthNm: 350 }),
    });

    await user.click(within(activePanel()).getByRole('button', { name: 'Save draft' }));
    const dialogForReload = await screen.findByRole('dialog', { name: /Save conflict/ });
    await user.click(within(dialogForReload).getByRole('button', { name: 'Reload server version' }));
    expect(within(dialogForReload).getByText(/Discard unsaved changes in your working copy and reload server draft v3/)).toBeInTheDocument();
    methods.set('m1', {
      ...methods.get('m1')!,
      draftVersion: 4,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 695, endWavelengthNm: 350 }),
    });
    const saves = vi.mocked(api.saveDraft).mock.calls.length;
    await user.click(within(dialogForReload).getByRole('button', { name: 'Confirm reload server version' }));
    const refreshed = within(await screen.findByRole('dialog', { name: /Save conflict/ }));
    expect(await refreshed.findByText('Server latest (v4)')).toBeInTheDocument();
    expect(refreshed.getByRole('alert')).toHaveTextContent(/v4.*working copy/i);
    expect(refreshed.getByText('790 nm')).toBeInTheDocument();
    expect(refreshed.getByText('695 nm')).toBeInTheDocument();
    expect(refreshed.queryByRole('button', { name: 'Confirm reload server version' })).not.toBeInTheDocument();
    const reload = refreshed.getByRole('button', { name: 'Reload server version' });
    await waitFor(() => expect(reload).toHaveFocus());
    expect(api.saveDraft).toHaveBeenCalledTimes(saves);

    await user.click(reload);
    expect(refreshed.getByText(/Discard unsaved changes in your working copy and reload server draft v4/)).toBeInTheDocument();
    await user.click(refreshed.getByRole('button', { name: 'Confirm reload server version' }));
    await waitFor(() => {
      const focused = document.activeElement;
      expect(
        focused?.closest('[role=tabpanel]')?.id === activePanel().id ||
        focused?.id === 'tab-method:m1',
      ).toBe(true);
    });

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('695');
    expect(api.saveDraft).toHaveBeenCalledTimes(saves);
    expect(within(activePanel()).getByRole('button', { name: 'Save draft' })).toBeDisabled();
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
    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 方法甲' }));
    await within(activePanel()).findByDisplayValue('方法甲');
    await user.click(screen.getByRole('tab', { name: libraryTitle }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Open 方法乙' }));
    await within(activePanel()).findByDisplayValue('方法乙');

    // Switch to Method 1, edit, submit save (in flight), make a subsequent edit, then switch to Method 2
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '710' } });
    await user.click(within(activePanel()).getByRole('button', { name: 'Save draft' }));
    fireEvent.change(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' }), { target: { value: '735' } });

    await user.click(screen.getByRole('tab', { name: '方法乙' }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('600');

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
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('600');

    // Switch back to Method 1 -> conflict dialog opens for Method 1 and subsequent edit 735 nm is preserved
    await user.click(screen.getByRole('tab', { name: '方法甲' }));
    const conflictDialog = await screen.findByRole('dialog', { name: /Save conflict/ });
    expect(within(conflictDialog).getByText('735 nm')).toBeInTheDocument();
    await user.click(within(conflictDialog).getByRole('button', { name: 'Cancel and keep' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(activePanel()).getByRole('textbox', { name: 'Start Wavelength' })).toHaveValue('735');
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
    await user.click(screen.getByRole('button', { name: 'Switch to dark theme' }));

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;

    await user.click(await within(activePanel()).findByRole('button', { name: 'Open 发布冲突方法' }));
    await within(activePanel()).findByDisplayValue('发布冲突方法');

    // Simulate Session A saving v2 while Session B is still clean on v1
    methods.set('m1', {
      ...m1,
      draftVersion: 2,
      configuration: scanConfiguration({ ...m1.configuration.acquisition!, startWavelengthNm: 640 }),
    });

    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Publish' }));
    const confirmDialog = await screen.findByRole('dialog', { name: 'Confirm method revision publication' });
    await user.click(within(confirmDialog).getByRole('button', { name: 'Confirm publish' }));

    const conflictDialog = await screen.findByRole('dialog', { name: /Publish conflict/ });
    expect(within(conflictDialog).getByText('640 nm')).toBeInTheDocument();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(within(activePanel()).getByRole('button', { name: 'Publish' })).toHaveFocus());
    expect(within(activePanel()).getByRole('button', { name: 'View conflict details' })).toBeInTheDocument();
  }, 20_000);

  it('clarifies that offline methods can save drafts without offering unsupported publishing', async () => {
    const user = userEvent.setup();
    const { api } = createFakeMethodServer();
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    const model = within(dialog.getByRole('group', { name: 'Target instrument model' }));
    const thermal = () => dialog.getByRole('radio', { name: 'Thermal Denaturation' });
    const offlineMessage = 'Drafts can be created, edited, and validated; Flow Pilot cannot publish or execute this combination yet.';

    expect(thermal()).toBeDisabled();
    expect(dialog.getByText('Lambda 35 Peak has no thermal denaturation hardware; thermal methods are unavailable.')).toBeInTheDocument();
    expect(dialog.queryByText(/Drafts can be created, edited, and validated/)).not.toBeInTheDocument();
    await user.click(model.getByRole('button', { name: 'Lambda 365+' }));
    expect(thermal()).toBeEnabled();
    expect(dialog.getByText(`Scan: ${offlineMessage}`)).toBeInTheDocument();
    await user.click(dialog.getByRole('radio', { name: 'Wavelength Program' }));
    expect(dialog.getByText(`Wavelength Program: ${offlineMessage}`)).toBeInTheDocument();
    await user.click(model.getByRole('button', { name: 'Lambda 35 Peak' }));
    expect(thermal()).toBeDisabled();
    expect(dialog.getByRole('radio', { name: 'Wavelength Program' })).toBeChecked();
    expect(dialog.getByText(`Wavelength Program: ${offlineMessage}`)).toBeInTheDocument();
    await user.clear(dialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(dialog.getByRole('textbox', { name: 'Method name' }), '离线波长程序');
    await user.click(dialog.getByRole('button', { name: 'Create and open editor' }));

    const editor = within(screen.getAllByRole('tabpanel')[0]!);
    expect(editor.getByRole('button', { name: 'Start acquisition (F5)' })).toBeDisabled();
    await user.click(editor.getByRole('button', { name: /^Version history/ }));
    expect(editor.getByRole('button', { name: 'Publish' })).toBeDisabled();
    await user.click(editor.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      configuration: expect.objectContaining({ methodType: 'WavelengthProgram', instrumentModel: 'Lambda 35 Peak' }),
    })));
  }, 20000);

  it('allows selecting, saving, validating, and publishing a PercentTransmittance (%T) method revision', async () => {
    const user = userEvent.setup();
    const { api, methods } = createFakeMethodServer();

    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);

    const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
    await user.click(activity.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'New method' }));
    const createDialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(createDialog.getByRole('radio', { name: 'Wavelength Program' })).toBeEnabled();
    expect(createDialog.getByRole('radio', { name: 'Time Drive' })).toBeEnabled();
    await user.clear(createDialog.getByRole('textbox', { name: 'Method name' }));
    await user.type(createDialog.getByRole('textbox', { name: 'Method name' }), '透射率方法');
    await user.click(createDialog.getByRole('button', { name: 'Create and open editor' }));

    const activePanel = () => screen.getAllByRole('tabpanel')[0]!;
    await screen.findByRole('heading', { name: /透射率方法/ });

    await user.click(within(activePanel()).getByRole('button', { name: 'Data Collection' }));
    const pctTButton = within(activePanel()).getByRole('button', { name: '%T' });
    expect(pctTButton).not.toBeDisabled();
    await user.click(pctTButton);

    await user.click(within(activePanel()).getByRole('button', { name: 'Save draft' }));
    await waitFor(() => {
      expect(methods.get('method-1')?.configuration.acquisition!.measurementMode).toBe('PercentTransmittance');
    });

    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    await user.click(within(activePanel()).getByRole('button', { name: 'Publish' }));
    const confirmDialog = await screen.findByRole('dialog', { name: 'Confirm method revision publication' });
    expect(within(confirmDialog).getByText(/Transmittance \(%T\)/)).toBeInTheDocument();
    await user.click(within(confirmDialog).getByRole('button', { name: 'Confirm publish' }));

    await waitFor(() => {
      expect(methods.get('method-1')?.latestPublishedRevision?.resultUnit).toBe('%T');
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });

    await user.click(within(activePanel()).getByRole('button', { name: /^Version history/ }));
    await user.click(await within(activePanel()).findByRole('button', { name: 'View read-only revision V1' }));
    const revPanel = screen.getAllByRole('tabpanel')[0]!;
    expect(await within(revPanel).findByText('Transmittance (%T)')).toBeInTheDocument();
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
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open 已归档方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '已归档方法' }));

    expect(editor.getAllByRole('status').some((el) => el.textContent?.includes('Archived (read-only)'))).toBe(true);
    expect(editor.getByRole('textbox', { name: /Method name/ })).toBeDisabled();
    expect(editor.getByRole('textbox', { name: /Description/ })).toBeDisabled();
    expect(editor.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(editor.getByRole('button', { name: 'Save As' })).toBeDisabled();

    const nav = within(editor.getByRole('navigation', { name: 'Method Sections' }));
    await user.click(nav.getByRole('button', { name: 'Data Collection' }));
    expect(editor.getByRole('textbox', { name: /Start Wavelength/ })).toBeDisabled();

    await user.click(nav.getByRole('button', { name: /^Sample Info/ }));
    expect(editor.getByRole('heading', { name: 'Frozen sample information' })).toBeVisible();
    expect(editor.queryByRole('button', { name: 'Format Table' })).not.toBeInTheDocument();

    await user.click(nav.getByRole('button', { name: /^Version history/ }));
    expect(editor.getByRole('button', { name: 'Publish' })).toBeDisabled();
    const viewRevBtn = await editor.findByRole('button', { name: 'View read-only revision V1' });
    expect(viewRevBtn).toBeEnabled();
    await user.click(viewRevBtn);
    expect(await within(screen.getAllByRole('tabpanel')[0]!).findByText(/Scan · Lambda 35 Peak/)).toBeInTheDocument();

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
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open 公式链方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '公式链方法' }));
    const nav = within(editor.getByRole('navigation', { name: 'Method Sections' }));
    await user.click(nav.getByRole('button', { name: /^Processing/ }));
    await user.click(await editor.findByRole('button', { name: 'Expand' }));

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
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open 格式问题方法' }));
    const editor = () => within(screen.getByRole('tabpanel', { name: '格式问题方法' }));
    await user.click(editor().getByRole('button', { name: 'Validate' }));

    const inspector = () => within(editor().getByRole('complementary', { name: 'Method inspector' }));
    await user.click(await inspector().findByRole('button', { name: /显示小数位数无效/ }));
    expect(await editor().findByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    expect(editor().getByRole('tab', { name: 'Columns' })).toHaveAttribute('aria-selected', 'true');

    await user.click(editor().getByRole('button', { name: 'Cancel' }));
    const nav = within(editor().getByRole('navigation', { name: 'Method Sections' }));
    expect(nav.getByRole('button', { name: /^Sample Info/ })).toHaveAttribute('aria-current', 'page');
    await user.click(inspector().getByRole('tab', { name: /^Issues \(/ }));
    await user.click(await inspector().findByRole('button', { name: /重复次数无效/ }));
    expect(await editor().findByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    expect(editor().getByRole('tab', { name: 'Table settings' })).toHaveAttribute('aria-selected', 'true');
  }, 20_000);

  it('allows switching accessory panes to inspect an archived method while keeping controls disabled', async () => {
    const user = userEvent.setup();
    const model = 'Lambda 365+';
    const accessories = changePeltier({}, { ...defaultPeltier('PTCK'), enabled: true, targetTemperatureC: -4 },
      { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] }, [5, 8]);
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
      peltierDecimalText: peltierTextForSettings(accessories.peltier),
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: model, referenceAcquisition,
        accessories,
      },
    };
    const { api } = createFakeMethodServer([archivedRoutine]);
    api.getReferenceScanProfile = vi.fn(async () => ({
      targetModel: model, defaults: referenceAcquisition, speeds: [], slits: [2],
      minLampSwitchWavelengthNm: 280, maxLampSwitchWavelengthNm: 450, linearCellChangerSlotCounts: [8],
      referenceTemperature: { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] },
    }));
    render(<Workbench methods={api} {...createStubAcquisitionClients()} />);
    await user.click(screen.getByRole('button', { name: openLibrary }));
    await user.click(await screen.findByRole('button', { name: 'Open 已归档附件方法' }));
    const editor = within(await screen.findByRole('tabpanel', { name: '已归档附件方法' }));
    await user.click(within(editor.getByRole('navigation', { name: 'Method Sections' })).getByRole('button', { name: /^Accessories/ }));

    const accessoryMenu = within(editor.getByRole('group', { name: 'Accessory selection' }));
    const routineTab = accessoryMenu.getByRole('button', { name: /Peltier/i });
    const cellChangerTab = accessoryMenu.getByRole('button', { name: /Cell Changer/i });
    expect(routineTab).toBeEnabled();
    expect(cellChangerTab).toBeEnabled();
    expect(cellChangerTab).toHaveAttribute('aria-pressed', 'true');
    expect(editor.getByRole('switch', { name: 'Enable Cell Changer' })).toBeDisabled();

    await user.click(routineTab);
    expect(routineTab).toHaveAttribute('aria-pressed', 'true');
    expect(editor.getByRole('textbox', { name: 'Target Temperature' })).toBeDisabled();
  }, 20_000);
});
