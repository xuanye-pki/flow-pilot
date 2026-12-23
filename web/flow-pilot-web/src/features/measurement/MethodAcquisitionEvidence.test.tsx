import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Workbench } from '../../app/Workbench';
import type {
  Lambda35PeakCapabilities,
  MethodApiClient,
  WavelengthScanMethodRevision,
  WavelengthScanMethodRevisionSummary,
} from '../methods/methodApi';
import type { FlowPilotApiClient } from './acquisitionApi';
import type { AcquisitionRealtimeClient } from './acquisitionRealtime';
import type { AcquisitionRecord } from './acquisitionTypes';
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

function makeRevision(): WavelengthScanMethodRevision {
  return {
    revisionId: '11111111-1111-1111-1111-111111111101',
    methodId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1',
    methodCode: 'M-071',
    methodName: '吸光度光学方法',
    methodDescription: 'V1 光学设置',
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
      lampSwitchWavelengthNm: 350,
    },
    effectiveLampSwitchWavelengthNm: 350,
    expectedPointCount: 201,
    scanSpeedNmPerMin: 480,
    resultUnit: 'A',
    semanticDigest: 'digest-v1',
    publishedAtUtc: '2026-12-07T08:00:00Z',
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
    currentInstrument: { displayName: 'Lambda 35 Peak #1', serialNumber: 'SIM-L35-7101' },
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
      hardwareIdentity: { serialNumber: 'SIM-L35-7101', model: 'GA', firmwareVersion: '0.4.5.18', hardwareVersion: '1.0' },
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

function makeMethodAcquisition(rev: WavelengthScanMethodRevision, overrides?: Partial<AcquisitionRecord>): AcquisitionRecord {
  return {
    acquisitionId: '22222222-2222-2222-2222-222222222201',
    requestId: '33333333-3333-3333-3333-333333333301',
    instrumentId: 'inst-phoenix-1',
    operationId: '44444444-4444-4444-4444-444444444401',
    sampleLabel: 'Abs-Sample-01',
    methodSnapshot: {
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      expectedPointCount: 201,
      actionType: 'PassiveScan',
      actionVersion: 1,
      semanticDigest: 'digest-acq',
      sourceKind: 'PublishedMethod',
      methodId: rev.methodId,
      methodCode: rev.methodCode,
      methodName: rev.methodName,
      methodRevisionId: rev.revisionId,
      methodRevisionNumber: rev.revisionNumber,
      scanSpeedNmPerMin: 480,
      measurementMode: 'Absorbance',
      resultUnit: 'A',
      slitBandwidthNm: 2,
      slitPositionIndex: 2,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 350,
      effectiveLampSwitchWavelengthNm: 350,
    },
    coverageState: 'Full',
    receivedPointCount: 201,
    expectedPointCount: 201,
    artifactId: '55555555-5555-5555-5555-555555555501',
    state: 'Completed',
    failureReason: null,
    version: 2,
    createdAtUtc: '2026-12-07T08:05:00Z',
    updatedAtUtc: '2026-12-07T08:05:10Z',
    methodId: rev.methodId,
    methodCode: rev.methodCode,
    methodName: rev.methodName,
    methodRevisionId: rev.revisionId,
    methodRevisionNumber: rev.revisionNumber,
    measurementMode: 'Absorbance',
    resultUnit: 'A',
    deviceEvidence: {
      stage: 'Completed',
      blockingReason: null,
      slitApplied: true,
      verifiedSlitPositionIndex: 2,
      verifiedSlitBandwidthNm: 2,
      lampsApplied: true,
      verifiedUvLampEnabled: true,
      verifiedVisibleLampEnabled: true,
      lampSwitchApplied: true,
      verifiedLampSwitchWavelengthNm: 350,
      speedApplied: true,
      verifiedScanSpeedCode: 7,
      readinessVerified: true,
      baselineOrReferenceVerified: true,
      unverifiedFields: [],
      observedAtUtc: '2026-12-07T08:05:09Z',
    },
    ...overrides,
  };
}

describe('Method-based acquisition and device evidence UI', () => {
  it('submits methodRevisionId, shows read-only MethodSnapshot and verified device evidence, and navigates from history to revision', async () => {
    const user = userEvent.setup();
    const rev = makeRevision();
    const completedAcq = makeMethodAcquisition(rev);
    const manualAcq: AcquisitionRecord = {
      acquisitionId: '22222222-2222-2222-2222-222222222299',
      requestId: '33333333-3333-3333-3333-333333333399',
      instrumentId: 'inst-phoenix-1',
      operationId: '44444444-4444-4444-4444-444444444499',
      sampleLabel: 'Legacy-Manual-01',
      methodSnapshot: {
        startWavelengthNm: 550,
        endWavelengthNm: 450,
        intervalNm: 1,
        scanSpeedCode: 7,
        expectedPointCount: 101,
        actionType: 'PassiveScan',
        actionVersion: 1,
        semanticDigest: 'legacy-digest',
      },
      coverageState: 'Full',
      receivedPointCount: 101,
      expectedPointCount: 101,
      artifactId: null,
      state: 'Completed',
      failureReason: null,
      version: 1,
      createdAtUtc: '2026-12-06T08:00:00Z',
      updatedAtUtc: '2026-12-06T08:00:10Z',
    };

    const status = makeOpenStatus();
    const methods: MethodApiClient = {
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(async () => []),
      create: vi.fn(),
      getMethod: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(async () => [toSummary(rev)]),
      getRevision: vi.fn(async () => rev),
    };

    const startAcquisition = vi.fn(async () => completedAcq);
    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => status),
      listAcquisitions: vi.fn(async () => ({ items: [completedAcq, manualAcq], totalCount: 2 })),
      getAcquisition: vi.fn(async (id) => (id === manualAcq.acquisitionId ? manualAcq : completedAcq)),
      getSpectrum: vi.fn(async (id) => ({
        acquisitionId: id,
        artifactId: null,
        isPartial: false,
        pointCount: 1,
        xUnit: 'nm',
        yUnit: 'A',
        points: [{ wavelengthNm: 500, signalValue: 0.42 }],
      })),
      getArtifactInfo: vi.fn(async () => ({
        artifactId: completedAcq.artifactId!,
        formatId: 'Pki.Matchar.DSet.IDSet2D',
        contentSha256: 'sha-256-abc',
        byteLength: 1024,
        isPartial: false,
        pointCount: 201,
        fileName: `${completedAcq.artifactId}.sp`,
        downloadUrl: `/api/acquisitions/${completedAcq.acquisitionId}/sp`,
        createdAtUtc: '2026-12-07T08:05:10Z',
      })),
      startAcquisition,
      stopAcquisition: vi.fn(async () => undefined),
      confirmRecovery: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'cs-1',
        connectionGeneration: 1,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
      checkMethodRevision: vi.fn(async () => ({
        isCompatible: true,
        canStartAcquisition: true,
        targetInstrument: {
          instrumentId: 'inst-phoenix-1',
          displayName: 'Lambda 35 Peak #1',
          model: 'Lambda 35 Peak',
          protocolModel: 'GA',
          serialNumber: 'SIM-L35-7101',
          isEnabled: true,
          isVerified: true,
          instrumentLinkState: 'CONNECTED',
          instrumentState: 'Idle',
          canAcceptNewWork: true,
        },
        revision: rev,
        compatibilityIssues: [],
        readinessBlockingReasons: [],
      })),
    };

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={makeRealtime()} />);

    // Select published method & start scan -> sends methodRevisionId
    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => expect(within(select).getByRole('option', { name: 'M-071 · 吸光度光学方法 · V1' })).toBeInTheDocument());
    await user.selectOptions(select, rev.revisionId);

    const startBtn = await screen.findByRole('button', { name: 'Start scan' });
    await waitFor(() => expect(startBtn).toBeEnabled());
    await user.click(startBtn);

    await waitFor(() => expect(startAcquisition).toHaveBeenCalledTimes(1));
    expect(startAcquisition).toHaveBeenCalledWith(expect.objectContaining({
      methodRevisionId: rev.revisionId,
    }));

    // Detail panel displays read-only snapshot, verified device evidence, result unit A, and .sp download
    const detailSection = await screen.findByRole('region', { name: /Abs-Sample-01/i });
    expect(within(detailSection).getByText(/Published method/)).toBeInTheDocument();
    expect(within(detailSection).getByText(/Device verification/)).toBeInTheDocument();
    expect(within(detailSection).getAllByText('350 nm')).toHaveLength(2);
    expect(within(detailSection).getByRole('link', { name: 'Download .sp' })).toBeInTheDocument();

    // History workspace displays both method-based and manual/legacy records
    await user.click(screen.getByRole('button', { name: 'Open Acquisition History' }));
    await screen.findByRole('heading', { name: 'Acquisition History', level: 1 });
    expect(await screen.findByText('Manual input')).toBeInTheDocument();

    // Open historical method acquisition tab -> click revision link -> opens method-revision:{id}
    await user.click(await screen.findByRole('button', { name: 'Abs-Sample-01' }));
    const revLink = await screen.findByRole('button', { name: /View revision V1/i });
    await user.click(revLink);
    expect(await screen.findByRole('tab', { name: '吸光度光学方法 · V1' })).toHaveAttribute('aria-selected', 'true');
  }, 20_000);

  it('displays unverified device evidence fields, setup failure stage, blocking reason, and preserved operationId', async () => {
    const user = userEvent.setup();
    const rev = makeRevision();
    const failedUnknownAcq = makeMethodAcquisition(rev, {
      acquisitionId: '22222222-2222-2222-2222-222222222202',
      operationId: '44444444-4444-4444-4444-444444444402',
      sampleLabel: 'Setup-Unknown-01',
      state: 'Unknown',
      coverageState: 'None',
      receivedPointCount: 0,
      artifactId: null,
      failureReason: 'LampControl timed out during optical setup.',
      deviceEvidence: {
        stage: 'LampSetup',
        blockingReason: '光源控制指令回执丢失（LampSetup），仪器操作结果未知。',
        slitApplied: true,
        verifiedSlitPositionIndex: 2,
        verifiedSlitBandwidthNm: 2,
        lampsApplied: false,
        verifiedUvLampEnabled: null,
        verifiedVisibleLampEnabled: null,
        lampSwitchApplied: false,
        verifiedLampSwitchWavelengthNm: null,
        speedApplied: false,
        verifiedScanSpeedCode: null,
        readinessVerified: true,
        baselineOrReferenceVerified: true,
        unverifiedFields: ['uvLampEnabled', 'visibleLampEnabled', 'lampSwitchWavelengthNm'],
        observedAtUtc: '2026-12-07T08:06:00Z',
      },
    });

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      listAcquisitions: vi.fn(async () => ({ items: [failedUnknownAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => failedUnknownAcq),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: failedUnknownAcq.acquisitionId,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(),
      stopAcquisition: vi.fn(),
      confirmRecovery: vi.fn(),
      rebuildInstrumentSession: vi.fn(),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={makeRealtime()} />);

    const detailSection = await screen.findByRole('region', { name: /Setup-Unknown-01/i });
    expect(within(detailSection).getAllByText(/Lamp setup|LampSetup/).length).toBeGreaterThanOrEqual(1);
    expect(within(detailSection).getByText(/光源控制指令回执丢失/)).toBeInTheDocument();
    expect(within(detailSection).getByText('44444444-4444-4444-4444-444444444402')).toBeInTheDocument();
    expect(within(detailSection).getAllByText(/Unverified/).length).toBeGreaterThanOrEqual(2);

    const recoveryAction = within(detailSection).getByRole('button', { name: /Open Status & Recovery/ });
    await user.click(recoveryAction);
    expect(await screen.findByRole('heading', { name: 'Status & Recovery', level: 1 })).toBeInTheDocument();
  }, 20_000);

  it('supports PercentTransmittance (%T) revision selection, live chunk preview unit, detail snapshot, and history traceability', async () => {
    const user = userEvent.setup();
    const baseRev = makeRevision();
    const pctTRev: WavelengthScanMethodRevision = {
      ...baseRev,
      revisionId: '33333333-3333-3333-3333-333333333301',
      methodCode: 'M-072',
      methodName: '透射率扫描方法',
      parameters: {
        ...baseRev.parameters,
        measurementMode: 'PercentTransmittance',
      },
      resultUnit: '%T',
      semanticDigest: 'digest-pct-t',
    };

    const pctTAcq = makeMethodAcquisition(pctTRev, {
      acquisitionId: '55555555-5555-5555-5555-555555555501',
      sampleLabel: 'PctT-Sample-01',
      measurementMode: 'PercentTransmittance',
      resultUnit: '%T',
      methodSnapshot: {
        ...makeMethodAcquisition(pctTRev).methodSnapshot,
        measurementMode: 'PercentTransmittance',
        resultUnit: '%T',
      },
    });

    const chunkHandlers = new Set<(e: { acquisitionId: string; startIndex: number; points: Array<{ wavelengthNm: number; signalValue: number | null }>; totalReceivedPoints: number; yUnit?: string | null }) => void>();
    const realtime: AcquisitionRealtimeClient = {
      ...makeRealtime(),
      onSpectrumChunkStaged: (handler) => {
        chunkHandlers.add(handler);
        return () => chunkHandlers.delete(handler);
      },
    };

    const status = makeOpenStatus();
    const methods: MethodApiClient = {
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(async () => []),
      create: vi.fn(),
      getMethod: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(async () => [toSummary(pctTRev)]),
      getRevision: vi.fn(async () => pctTRev),
    };

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => status),
      listAcquisitions: vi.fn(async () => ({ items: [pctTAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => pctTAcq),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: pctTAcq.acquisitionId,
        artifactId: pctTAcq.artifactId,
        isPartial: false,
        pointCount: 1,
        xUnit: 'nm',
        yUnit: '%T',
        points: [{ wavelengthNm: 500, signalValue: 56.23 }],
      })),
      getArtifactInfo: vi.fn(async () => ({
        artifactId: pctTAcq.artifactId!,
        formatId: 'Pki.Matchar.DSet.IDSet2D',
        contentSha256: 'sha-pct-t',
        byteLength: 1024,
        isPartial: false,
        pointCount: 201,
        fileName: `${pctTAcq.artifactId}.sp`,
        downloadUrl: `/api/acquisitions/${pctTAcq.acquisitionId}/sp`,
        createdAtUtc: '2026-12-07T08:05:10Z',
      })),
      startAcquisition: vi.fn(async () => pctTAcq),
      stopAcquisition: vi.fn(async () => undefined),
      confirmRecovery: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(),
      checkMethodRevision: vi.fn(async () => ({
        isCompatible: true,
        canStartAcquisition: true,
        targetInstrument: {
          instrumentId: 'inst-phoenix-1',
          displayName: 'Lambda 35 Peak #1',
          model: 'Lambda 35 Peak',
          protocolModel: 'GA',
          serialNumber: 'SIM-L35-7101',
          isEnabled: true,
          isVerified: true,
          instrumentLinkState: 'CONNECTED',
          instrumentState: 'Idle',
          canAcceptNewWork: true,
        },
        revision: pctTRev,
        compatibilityIssues: [],
        readinessBlockingReasons: [],
      })),
    };

    render(<Workbench methods={methods} apiClient={apiClient} realtimeClient={realtime} />);

    // Select %T published method -> fixed parameters show Transmittance (%T)
    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const select = await screen.findByRole('combobox', { name: 'Published method revision' });
    await waitFor(() => expect(within(select).getByRole('option', { name: 'M-072 · 透射率扫描方法 · V1' })).toBeInTheDocument());
    await user.selectOptions(select, pctTRev.revisionId);
    expect((await screen.findAllByText('Transmittance (%T)')).length).toBeGreaterThanOrEqual(1);

    // Detail panel & spectrum plot & meta reflect %T
    const detailSection = await screen.findByRole('region', { name: /PctT-Sample-01/i });
    expect(within(detailSection).getByText('Unit %T')).toBeInTheDocument();
    expect(within(detailSection).getByText('Transmittance (%T)')).toBeInTheDocument();
    const initialPlot = await screen.findByRole('img', { name: /Spectrum plot/ });
    expect(initialPlot).toHaveAttribute('aria-description', 'Y-axis Transmittance (%T)');
    expect(initialPlot).toHaveAttribute('data-y-unit', '%T');
    expect(screen.getAllByText(/Result unit/).length).toBeGreaterThanOrEqual(2);

    // Live SignalR chunk with yUnit '%T' preserves %T plot unit
    for (const h of chunkHandlers) {
      h({
        acquisitionId: pctTAcq.acquisitionId,
        startIndex: 0,
        points: [{ wavelengthNm: 500, signalValue: 56.23 }],
        totalReceivedPoints: 1,
        yUnit: '%T',
      });
    }
    const livePlot = await screen.findByRole('img', { name: 'Spectrum plot, 1 data points' });
    expect(livePlot).toHaveAttribute('aria-description', 'Y-axis Transmittance (%T)');
    expect(livePlot).toHaveAttribute('data-y-unit', '%T');

    // History workspace displays %T unit and allows searching by %T
    await user.click(screen.getByRole('button', { name: 'Open Acquisition History' }));
    await screen.findByRole('heading', { name: 'Acquisition History', level: 1 });
    await waitFor(() => expect(screen.getAllByText('%T').length).toBeGreaterThanOrEqual(1));
    const searchInput = screen.getByRole('textbox', { name: 'Search acquisitions' });
    await user.type(searchInput, '%T');
    expect(await screen.findByRole('button', { name: 'PctT-Sample-01' })).toBeInTheDocument();
  }, 20_000);

  it('preserves raw unknown measurement mode without coercing to A, displays — when absent, and uses localized outcome label', async () => {
    const user = userEvent.setup();
    const rev = makeRevision();
    const unknownModeAcq = makeMethodAcquisition(rev, {
      acquisitionId: '66666666-6666-6666-6666-666666666601',
      sampleLabel: 'UnknownMode-Sample-01',
      state: 'Failed',
      coverageState: 'None',
      receivedPointCount: 0,
      artifactId: null,
      failureReason: '未知测量模式未受支持',
      measurementMode: 'PercentReflectance',
      resultUnit: undefined,
      methodSnapshot: {
        ...makeMethodAcquisition(rev).methodSnapshot,
        measurementMode: 'PercentReflectance',
        resultUnit: undefined,
      },
      deviceEvidence: null,
    });

    const absentModeAcq: AcquisitionRecord = {
      acquisitionId: '66666666-6666-6666-6666-666666666602',
      requestId: '33333333-3333-3333-3333-333333333398',
      instrumentId: 'inst-phoenix-1',
      operationId: null,
      sampleLabel: 'AbsentMode-Sample-02',
      methodSnapshot: {
        startWavelengthNm: 600,
        endWavelengthNm: 400,
        intervalNm: 1,
        scanSpeedCode: 7,
        expectedPointCount: 201,
        actionType: 'PassiveScan',
        actionVersion: 1,
        semanticDigest: 'absent-digest',
      },
      coverageState: 'Full',
      receivedPointCount: 201,
      expectedPointCount: 201,
      artifactId: null,
      state: 'Completed',
      failureReason: null,
      version: 1,
      createdAtUtc: '2026-12-06T09:00:00Z',
      updatedAtUtc: '2026-12-06T09:01:00Z',
    };

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      listAcquisitions: vi.fn(async () => ({ items: [unknownModeAcq, absentModeAcq], totalCount: 2 })),
      getAcquisition: vi.fn(async (id) => (id === absentModeAcq.acquisitionId ? absentModeAcq : unknownModeAcq)),
      getSpectrum: vi.fn(async (id) => ({
        acquisitionId: id,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: '',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(),
      stopAcquisition: vi.fn(),
      confirmRecovery: vi.fn(),
      rebuildInstrumentSession: vi.fn(),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={makeRealtime()} />);

    const detailSection = await screen.findByRole('region', { name: /UnknownMode-Sample-01/i });
    expect(within(detailSection).getByText(/Outcome detail:/)).toBeInTheDocument();
    expect(within(detailSection).getByText('PercentReflectance')).toBeInTheDocument();
    expect(within(detailSection).getByText('Unit PercentReflectance')).toBeInTheDocument();
    expect(within(detailSection).queryByText('Unit A')).not.toBeInTheDocument();

    // History table shows raw server code for unknown mode and '—' for absent mode/unit (never coerces to 'A')
    await user.click(screen.getByRole('button', { name: 'Open Acquisition History' }));
    await screen.findByRole('heading', { name: 'Acquisition History', level: 1 });
    await waitFor(() => {
      expect(screen.getByText('PercentReflectance')).toBeInTheDocument();
      expect(screen.queryByText(/^A$/)).not.toBeInTheDocument();
    });
  }, 20_000);

  it('keeps an archived selected revision visible for inspection but blocks new measurements and fresh choices', async () => {
    const user = userEvent.setup();
    const original = makeRevision();
    const active = { ...toSummary(original), revisionId: 'another-revision', methodId: 'another-method', methodName: '备用方法' };
    let catalogue = [toSummary(original), active];
    const methods: MethodApiClient = {
      getCapabilities: vi.fn(), list: vi.fn(), create: vi.fn(), getMethod: vi.fn(), saveDraft: vi.fn(),
      validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(async () => catalogue), getRevision: vi.fn(async () => original),
    };
    const status = makeOpenStatus();
    const startAcquisition = vi.fn();
    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => status),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(), getSpectrum: vi.fn(), getArtifactInfo: vi.fn(), startAcquisition, stopAcquisition: vi.fn(),
      confirmRecovery: vi.fn(), rebuildInstrumentSession: vi.fn(),
    };
    const workspace = () => <Workbench methods={methods} apiClient={apiClient} realtimeClient={makeRealtime()} />;
    const opened = render(workspace());
    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const selector = await screen.findByRole('combobox', { name: 'Published method revision' });
    await within(selector).findByRole('option', { name: /吸光度光学方法/ });
    await user.selectOptions(selector, original.revisionId);
    const start = screen.getByRole('button', { name: 'Start scan' });
    await waitFor(() => expect(start).toBeEnabled());

    catalogue = [{ ...toSummary(original), isArchived: true }, active];
    await user.click(screen.getByRole('button', { name: 'Refresh revisions' }));
    const retained = await within(selector).findByRole('option', { name: /吸光度光学方法.*archived/i });
    expect(retained).toBeDisabled();
    expect(selector).toHaveValue(original.revisionId);
    expect(start).toBeDisabled();
    expect(screen.getByText(/archived.*starting a new scan/i)).toBeVisible();
    expect(startAcquisition).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'View read-only revision' }));
    await waitFor(() => expect(methods.getRevision).toHaveBeenCalledWith(original.revisionId));

    opened.unmount();
    render(workspace());
    await user.click(await screen.findByRole('button', { name: 'Published method' }));
    const reopened = await screen.findByRole('combobox', { name: 'Published method revision' });
    expect(await within(reopened).findByRole('option', { name: /备用方法/ })).toBeEnabled();
    expect(within(reopened).queryByRole('option', { name: /吸光度光学方法/ })).not.toBeInTheDocument();
    expect(reopened).toHaveValue('');
  });
});
