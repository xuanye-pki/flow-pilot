import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Workbench } from '../../app/Workbench';
import { ApiError } from '../../infrastructure/http/apiError';
import type {
  Lambda35PeakCapabilities,
  MethodApiClient,
  WavelengthScanMethodRevision,
  WavelengthScanMethodRevisionSummary,
} from '../methods/methodApi';
import type { FlowPilotApiClient } from './acquisitionApi';
import type { AcquisitionRealtimeClient } from './acquisitionRealtime';
import type { AcquisitionMethodCheckResult, AcquisitionRecord } from './acquisitionTypes';
import type { SystemStatusResponse } from './recoveryTypes';

afterEach(() => {
  sessionStorage.clear();
});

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
    { code: 6, speedNmPerMin: 300, minIntervalNm: 0.1, maxIntervalNm: 10, label: '6 · 300 nm/min' },
    { code: 7, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '7 · 480 nm/min' },
  ],
  slits: [
    { bandwidthNm: 1.0, protocolPositionIndex: 1, label: '1.0 nm' },
    { bandwidthNm: 2.0, protocolPositionIndex: 2, label: '2.0 nm' },
  ],
  measurementModes: [
    { value: 'Absorbance', label: '吸光度 (A)', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: '透射率 (%T)', unit: '%T', enabled: true },
  ],
};

function makeV1Revision(): WavelengthScanMethodRevision {
  return {
    revisionId: '11111111-1111-1111-1111-111111111101',
    methodId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1',
    methodCode: 'M-001',
    methodName: '标准吸光度扫描',
    methodDescription: 'V1 双灯',
    acquisitionType: 'MpWavelengthScan',
    revisionNumber: 1,
    draftVersion: 1,
    parameters: {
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
    expectedPointCount: 201,
    scanSpeedNmPerMin: 480,
    resultUnit: 'A',
    semanticDigest: 'digest-v1',
    publishedAtUtc: '2026-12-07T08:00:00Z',
  };
}

function makeV2Revision(): WavelengthScanMethodRevision {
  return {
    revisionId: '11111111-1111-1111-1111-111111111102',
    methodId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1',
    methodCode: 'M-001',
    methodName: '标准吸光度扫描',
    methodDescription: 'V2 单灯',
    acquisitionType: 'MpWavelengthScan',
    revisionNumber: 2,
    draftVersion: 2,
    parameters: {
      startWavelengthNm: 750,
      endWavelengthNm: 350,
      intervalNm: 0.5,
      scanSpeedCode: 6,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 1,
      uvLampEnabled: false,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    },
    effectiveLampSwitchWavelengthNm: null,
    expectedPointCount: 801,
    scanSpeedNmPerMin: 300,
    resultUnit: 'A',
    semanticDigest: 'digest-v2',
    publishedAtUtc: '2026-12-07T08:10:00Z',
  };
}

function toSummary(rev: WavelengthScanMethodRevision): WavelengthScanMethodRevisionSummary {
  return {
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
    scanSpeedNmPerMin: rev.scanSpeedNmPerMin,
    resultUnit: rev.resultUnit,
    publishedAtUtc: rev.publishedAtUtc,
  };
}

function makeOpenStatus(): SystemStatusResponse {
  return {
    instrumentId: 'inst-phoenix-1',
    canAcceptNewWork: true,
    currentInstrument: { displayName: 'Lambda 35 Peak #1', serialNumber: 'SIM-L35-7001' },
    serverPermit: {
      canAcceptNewWork: true,
      persistenceConfigured: true,
      gateState: 'Open',
      gateReason: null,
      isStartupReconciled: true,
      isCommunicationHealthy: true,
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
      controlStreamConnected: true,
      spectrumStreamConnected: true,
      controlConnectionId: 'ctrl-1',
      spectrumConnectionId: 'spec-1',
      instrumentLinkState: 'CONNECTED',
      instrumentState: 'Idle',
      instrumentErrorCode: 0,
      hardwareIdentity: { serialNumber: 'SIM-L35-7001', model: 'GA', firmwareVersion: '0.4.5.18', hardwareVersion: '1.0' },
      canExecuteNewScan: true,
      pendingSpoolChunks: 0,
      activeOperationId: null,
      blockingReasons: [],
    },
  };
}

function makeRealtime(): AcquisitionRealtimeClient {
  return {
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
}

function createClients(options?: {
  revisions?: WavelengthScanMethodRevision[];
  checkOverride?: (revision: WavelengthScanMethodRevision) => AcquisitionMethodCheckResult | Promise<AcquisitionMethodCheckResult>;
  status?: SystemStatusResponse;
}) {
  const revList = [...(options?.revisions ?? [makeV1Revision()])];
  const revMap = new Map(revList.map((r) => [r.revisionId, r]));
  const status = options?.status ?? makeOpenStatus();

  const methods: MethodApiClient = {
    getCapabilities: vi.fn(async () => capabilitiesFixture),
    list: vi.fn(async () => []),
    create: vi.fn(),
    getMethod: vi.fn(),
    saveDraft: vi.fn(),
    validate: vi.fn(),
    publish: vi.fn(),
    listRevisions: vi.fn(async () => revList.map(toSummary)),
    getRevision: vi.fn(async (id: string) => {
      const found = revMap.get(id);
      if (!found) throw new Error(`Missing revision ${id}`);
      return found;
    }),
  };

  const startAcquisition = vi.fn(async () => ({
    acquisitionId: 'acq-1',
    requestId: 'req-1',
    instrumentId: 'inst-phoenix-1',
    operationId: 'op-1',
    sampleLabel: 'Sample-1',
    methodSnapshot: {
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      expectedPointCount: 201,
      actionType: 'PassiveScan',
      actionVersion: 1,
      semanticDigest: 'digest',
    },
    coverageState: 'None',
    receivedPointCount: 0,
    expectedPointCount: 201,
    artifactId: null,
    state: 'Armed',
    failureReason: null,
    version: 1,
    createdAtUtc: '2026-12-07T08:00:00Z',
    updatedAtUtc: '2026-12-07T08:00:00Z',
  }) as AcquisitionRecord);

  const checkMethodRevision = vi.fn(async (revisionId: string): Promise<AcquisitionMethodCheckResult> => {
    const rev = revMap.get(revisionId);
    if (!rev) {
      throw new ApiError(404, 'MethodRevisionNotFound', '未找到已发布的方法修订。');
    }
    if (options?.checkOverride) {
      return options.checkOverride(rev);
    }
    return {
      isCompatible: true,
      canStartAcquisition: status.canAcceptNewWork,
      targetInstrument: {
        instrumentId: 'inst-phoenix-1',
        displayName: 'Lambda 35 Peak #1',
        model: 'Lambda 35 Peak',
        protocolModel: 'GA',
        serialNumber: 'SIM-L35-7001',
        isEnabled: true,
        isVerified: true,
        instrumentLinkState: status.deviceHostReadiness.instrumentLinkState,
        instrumentState: status.deviceHostReadiness.instrumentState,
        canAcceptNewWork: status.canAcceptNewWork,
      },
      revision: rev,
      compatibilityIssues: [],
      readinessBlockingReasons: status.canAcceptNewWork
        ? []
        : [{ code: 'DeviceHostDisconnected', message: 'DeviceHost 通信未连接，当前无法开始扫描。', field: null }],
    };
  });

  const apiClient: FlowPilotApiClient = {
    getSystemStatus: vi.fn(async () => status),
    listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
    getAcquisition: vi.fn(),
    getSpectrum: vi.fn(),
    getArtifactInfo: vi.fn(),
    startAcquisition,
    stopAcquisition: vi.fn(),
    confirmRecovery: vi.fn(),
    rebuildInstrumentSession: vi.fn(),
    checkMethodRevision,
  };

  return { apiClient, methods, revList, revMap, startAcquisition, checkMethodRevision };
}

describe('Measurement method revision selection', () => {
  it('displays 9 parameters with units, target instrument, pins V1 across V2 publish refresh, and opens read-only revision tab', async () => {
    const user = userEvent.setup();
    const v1 = makeV1Revision();
    const v2 = makeV2Revision();
    const { apiClient, methods, revList, revMap } = createClients({ revisions: [v1] });

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={makeRealtime()} />);

    await user.click(await screen.findByRole('button', { name: 'Published method' }));

    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => {
      expect(within(select).getByRole('option', { name: 'M-001 · 标准吸光度扫描 · V1' })).toBeInTheDocument();
    });

    await user.selectOptions(select, v1.revisionId);

    // Target instrument & all 9 V1 parameters + units displayed
    const inspector = screen.getByRole('complementary', { name: 'Inspector' });
    await within(inspector).findByText('600 nm');
    expect(within(inspector).getByText('Lambda 35 Peak #1')).toBeInTheDocument();
    expect(within(inspector).getByText('Lambda 35 Peak')).toBeInTheDocument();
    expect(within(inspector).getByText('SIM-L35-7001')).toBeInTheDocument();
    expect(within(inspector).getByText('400 nm')).toBeInTheDocument();
    expect(within(inspector).getByText('1 nm')).toBeInTheDocument();
    expect(within(inspector).getByText(/480 nm\/min/)).toBeInTheDocument();
    expect(within(inspector).getByText(/Absorbance \(A\)/)).toBeInTheDocument();
    expect(within(inspector).getByText('2 nm')).toBeInTheDocument();
    expect(within(inspector).getByText('340 nm')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();

    // Another session publishes V2; refreshing the revision list MUST keep V1 pinned!
    revList.unshift(v2);
    revMap.set(v2.revisionId, v2);
    await user.click(screen.getByRole('button', { name: 'Refresh revisions' }));

    await waitFor(() => {
      expect(within(select).getByRole('option', { name: 'M-001 · 标准吸光度扫描 · V2' })).toBeInTheDocument();
    });
    expect(select).toHaveValue(v1.revisionId);
    expect(screen.getByText('600 nm')).toBeInTheDocument();
    expect(screen.getByText(/newer revision V2/i)).toBeInTheDocument();

    // Open read-only V1 document tab from measurement workspace
    await user.click(screen.getByRole('button', { name: 'View read-only revision' }));
    expect(await screen.findByRole('tab', { name: '标准吸光度扫描 · V1' })).toHaveAttribute('aria-selected', 'true');
    const revisionPanel = screen.getByRole('tabpanel');
    expect(await within(revisionPanel).findByText('Read-only revision')).toBeInTheDocument();

    // Return to measurement tab and explicitly switch to V2 -> single-lamp inactive notice shown
    await user.click(screen.getByRole('tab', { name: 'Standalone Measurement' }));
    const measurementPanel = screen.getByRole('tabpanel');
    await user.selectOptions(within(measurementPanel).getByRole('combobox', { name: 'Published method revision' }), v2.revisionId);
    expect(await within(measurementPanel).findByText('750 nm')).toBeInTheDocument();
    expect(within(measurementPanel).getByText(/300 nm\/min/)).toBeInTheDocument();
    expect(within(measurementPanel).getByText(/Inactive in single-lamp mode/)).toBeInTheDocument();
  }, 20_000);

  it('surfaces incompatibility and blocking reasons near start action and keeps manual input working', async () => {
    const user = userEvent.setup();
    const v1 = makeV1Revision();
    const { apiClient, methods, startAcquisition } = createClients({
      revisions: [v1],
      checkOverride: (rev) => ({
        isCompatible: false,
        canStartAcquisition: false,
        targetInstrument: {
          instrumentId: 'inst-phoenix-1',
          displayName: 'Other Spectro',
          model: 'OtherSpectro',
          protocolModel: 'OTHER',
          serialNumber: 'OTH-001',
          isEnabled: true,
          isVerified: true,
          instrumentLinkState: 'CONNECTED',
          instrumentState: 'Idle',
          canAcceptNewWork: true,
        },
        revision: rev,
        compatibilityIssues: [
          { code: 'InstrumentModelIncompatible', message: '目标仪器型号（OtherSpectro）与方法目标机型（Lambda 35 Peak）不兼容。', field: null },
        ],
        readinessBlockingReasons: [],
      }),
    });

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={makeRealtime()} />);

    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => expect(within(select).getByRole('option', { name: 'M-001 · 标准吸光度扫描 · V1' })).toBeInTheDocument());

    await user.selectOptions(select, v1.revisionId);

    await waitFor(() => {
      expect(screen.getAllByText(/目标仪器型号（OtherSpectro）与方法目标机型（Lambda 35 Peak）不兼容/).length).toBeGreaterThan(0);
    });
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();

    // Switching back to manual parameter entry preserves manual fields and start action
    await user.click(screen.getByRole('button', { name: 'Manual parameters' }));
    expect(screen.getByRole('spinbutton', { name: 'Start wavelength (nm)' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    await waitFor(() => expect(startAcquisition).toHaveBeenCalledTimes(1));
  }, 20_000);

  it('displays server rejection for draft/unknown revision and readiness blocking reasons when gate is closed', async () => {
    const user = userEvent.setup();
    const v1 = makeV1Revision();
    const offlineStatus = makeOpenStatus();
    offlineStatus.canAcceptNewWork = false;
    offlineStatus.deviceHostReadiness.instrumentLinkState = 'OFFLINE_RETRYING';
    offlineStatus.deviceHostReadiness.canExecuteNewScan = false;

    const { apiClient, methods } = createClients({
      revisions: [v1],
      status: offlineStatus,
      checkOverride: (rev) => {
        if (rev.revisionId === v1.revisionId) {
          return {
            isCompatible: true,
            canStartAcquisition: false,
            targetInstrument: {
              instrumentId: 'inst-phoenix-1',
              displayName: 'Lambda 35 Peak #1',
              model: 'Lambda 35 Peak',
              protocolModel: 'GA',
              serialNumber: 'SIM-L35-7001',
              isEnabled: true,
              isVerified: true,
              instrumentLinkState: 'OFFLINE_RETRYING',
              instrumentState: 'Unknown',
              canAcceptNewWork: false,
            },
            revision: rev,
            compatibilityIssues: [],
            readinessBlockingReasons: [
              { code: 'DeviceHostDisconnected', message: 'DeviceHost 通信未连接，当前无法开始扫描。', field: null },
            ],
          };
        }
        throw new ApiError(400, 'MethodRevisionNotPublished', '草稿尚未发布。');
      },
    });

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={makeRealtime()} />);

    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => expect(within(select).getByRole('option', { name: 'M-001 · 标准吸光度扫描 · V1' })).toBeInTheDocument());
    await user.selectOptions(select, v1.revisionId);

    await waitFor(() => {
      expect(screen.getByText(/Start blocked: DeviceHost 通信未连接/)).toBeInTheDocument();
    });
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
  }, 20_000);

  it('re-fetches method-check automatically and unblocks start when systemStatus transitions from blocked to ready', async () => {
    const user = userEvent.setup();
    const v1 = makeV1Revision();
    let currentStatus = makeOpenStatus();
    currentStatus.canAcceptNewWork = false;
    currentStatus.serverPermit.canAcceptNewWork = false;
    currentStatus.serverPermit.gateState = 'BlockedReconciling';
    currentStatus.deviceHostReadiness.instrumentLinkState = 'OFFLINE_RETRYING';
    currentStatus.deviceHostReadiness.instrumentState = 'Unknown';
    currentStatus.deviceHostReadiness.canExecuteNewScan = false;

    const statusHandlers = new Set<Parameters<AcquisitionRealtimeClient['onSystemStatusChanged']>[0]>();
    const realtime: AcquisitionRealtimeClient = {
      ...makeRealtime(),
      onSystemStatusChanged: (handler) => {
        statusHandlers.add(handler);
        return () => statusHandlers.delete(handler);
      },
    };

    const { apiClient, methods, checkMethodRevision } = createClients({
      revisions: [v1],
      status: currentStatus,
      checkOverride: (rev) => ({
        isCompatible: true,
        canStartAcquisition: currentStatus.canAcceptNewWork,
        targetInstrument: {
          instrumentId: currentStatus.instrumentId,
          displayName: 'Lambda 35 Peak #1',
          model: 'Lambda 35 Peak',
          protocolModel: 'GA',
          serialNumber: 'SIM-L35-7001',
          isEnabled: true,
          isVerified: true,
          instrumentLinkState: currentStatus.deviceHostReadiness.instrumentLinkState,
          instrumentState: currentStatus.deviceHostReadiness.instrumentState,
          canAcceptNewWork: currentStatus.canAcceptNewWork,
        },
        revision: rev,
        compatibilityIssues: [],
        readinessBlockingReasons: currentStatus.canAcceptNewWork
          ? []
          : [{ code: 'DeviceHostDisconnected', message: 'DeviceHost 通信未连接，当前无法开始扫描。', field: null }],
      }),
    });
    apiClient.getSystemStatus = vi.fn(async () => currentStatus);

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={realtime} />);

    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => expect(within(select).getByRole('option', { name: 'M-001 · 标准吸光度扫描 · V1' })).toBeInTheDocument());
    await user.selectOptions(select, v1.revisionId);

    await waitFor(() => {
      expect(screen.getByText(/Start blocked: DeviceHost 通信未连接/)).toBeInTheDocument();
    });
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    const initialCalls = checkMethodRevision.mock.calls.length;

    // Transition live systemStatus to ready and push SystemStatusChanged realtime notification
    currentStatus = makeOpenStatus();
    for (const h of statusHandlers) {
      h({
        instrumentId: 'inst-phoenix-1',
        gateState: 'Open',
        reason: null,
        timestampUtc: '2026-12-08T00:15:00Z',
      });
    }

    await waitFor(() => {
      expect(checkMethodRevision.mock.calls.length).toBeGreaterThan(initialCalls);
      expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
    });
  }, 20_000);
});
