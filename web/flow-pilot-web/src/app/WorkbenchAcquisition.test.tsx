import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Workbench } from './Workbench';
import type { WorkflowContent, WorkflowDraftResponse } from '../features/workflows/designer/workflowClient';
import { chiantiDefinition } from '../features/workflows/designer/workflowSchema';
import { createHttpApiClient, type FlowPilotApiClient } from '../features/measurement/acquisitionApi';
import type {
  AcquisitionRealtimeClient,
  AcquisitionUpdatedHubEvent,
  SpectrumChunkStagedHubEvent,
  SystemStatusChangedHubEvent,
} from '../features/measurement/acquisitionRealtime';
import type { AcquisitionRecord, AcquisitionSpectrumResult, ArtifactInfo } from '../features/measurement/acquisitionTypes';
import type { SystemStatusResponse } from '../features/measurement/recoveryTypes';

afterEach(() => {
  sessionStorage.clear();
});
import { PENDING_SCAN_STORAGE_KEY } from '../features/measurement/useAcquisitionConsole';
import { ApiError, TransportError } from '../infrastructure/http/apiError';

const requestPath = (input: RequestInfo | URL) =>
  new URL(typeof input === 'string' ? input : input instanceof URL ? input.href : input.url, 'http://localhost').pathname;

class FakeRealtimeClient implements AcquisitionRealtimeClient {
  readonly subscribedInstruments: string[] = [];
  readonly subscribedAcquisitions: string[] = [];

  private acqHandlers = new Set<(e: AcquisitionUpdatedHubEvent) => void>();
  private chunkHandlers = new Set<(e: SpectrumChunkStagedHubEvent) => void>();
  private statusHandlers = new Set<(e: SystemStatusChangedHubEvent) => void>();
  private reconnectingHandlers = new Set<(err?: Error) => void>();
  private reconnectedHandlers = new Set<(id?: string) => void>();
  private closeHandlers = new Set<(err?: Error) => void>();

  start = vi.fn(async () => undefined);
  stop = vi.fn(async () => undefined);

  subscribeInstrument = vi.fn(async (instrumentId: string) => {
    this.subscribedInstruments.push(instrumentId);
  });

  unsubscribeInstrument = vi.fn(async () => undefined);

  subscribeAcquisition = vi.fn(async (acquisitionId: string) => {
    this.subscribedAcquisitions.push(acquisitionId);
  });

  unsubscribeAcquisition = vi.fn(async () => undefined);

  onAcquisitionUpdated(handler: (event: AcquisitionUpdatedHubEvent) => void): () => void {
    this.acqHandlers.add(handler);
    return () => this.acqHandlers.delete(handler);
  }

  onSpectrumChunkStaged(handler: (event: SpectrumChunkStagedHubEvent) => void): () => void {
    this.chunkHandlers.add(handler);
    return () => this.chunkHandlers.delete(handler);
  }

  onSystemStatusChanged(handler: (event: SystemStatusChangedHubEvent) => void): () => void {
    this.statusHandlers.add(handler);
    return () => this.statusHandlers.delete(handler);
  }

  onReconnecting(handler: (error?: Error) => void): () => void {
    this.reconnectingHandlers.add(handler);
    return () => this.reconnectingHandlers.delete(handler);
  }

  onReconnected(handler: (connectionId?: string) => void): () => void {
    this.reconnectedHandlers.add(handler);
    return () => this.reconnectedHandlers.delete(handler);
  }

  onClose(handler: (error?: Error) => void): () => void {
    this.closeHandlers.add(handler);
    return () => this.closeHandlers.delete(handler);
  }

  emitAcquisitionUpdated(event: AcquisitionUpdatedHubEvent): void {
    for (const h of this.acqHandlers) h(event);
  }

  emitSpectrumChunkStaged(event: SpectrumChunkStagedHubEvent): void {
    for (const h of this.chunkHandlers) h(event);
  }

  emitSystemStatusChanged(event: SystemStatusChangedHubEvent): void {
    for (const h of this.statusHandlers) h(event);
  }

  emitReconnecting(): void {
    for (const h of this.reconnectingHandlers) h(new Error('Simulated network drop'));
  }

  emitReconnected(): void {
    for (const h of this.reconnectedHandlers) h('reconnected-conn-2');
  }
}

function makeOpenStatus(version = 3): SystemStatusResponse {
  return {
    instrumentId: 'inst-phoenix-1',
    canAcceptNewWork: true,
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
      runtimeVersion: version,
      activeOperationId: null,
      canSubmitConfirmation: false,
      pendingConfirmationOperations: [],
      latestConfirmation: null,
    },
    deviceHostReadiness: {
      deviceHostId: 'host-1',
      hostSessionId: 'hs-1',
      hostGeneration: 2,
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
      hardwareIdentity: {
        serialNumber: 'L35-9901',
        model: 'GA',
        firmwareVersion: '0.4.5.18',
        hardwareVersion: '1.0',
      },
      canExecuteNewScan: true,
      pendingSpoolChunks: 0,
      activeOperationId: null,
      blockingReasons: [],
    },
  };
}

function makeAcquisition(overrides?: Partial<AcquisitionRecord>): AcquisitionRecord {
  return {
    acquisitionId: '11111111-1111-1111-1111-111111111111',
    requestId: '22222222-2222-2222-2222-222222222222',
    instrumentId: 'inst-phoenix-1',
    operationId: '33333333-3333-3333-3333-333333333333',
    sampleLabel: 'Cabernet-Batch-01',
    methodSnapshot: {
      startWavelengthNm: 600,
      endWavelengthNm: 500,
      intervalNm: 2,
      scanSpeedCode: 7,
      expectedPointCount: 51,
      actionType: 'PassiveScan',
      actionVersion: 1,
      semanticDigest: 'sha256-method-digest-abc123',
    },
    coverageState: 'Full',
    receivedPointCount: 51,
    expectedPointCount: 51,
    artifactId: '44444444-4444-4444-4444-444444444444',
    state: 'Completed',
    failureReason: null,
    version: 4,
    createdAtUtc: '2026-11-26T10:00:00Z',
    updatedAtUtc: '2026-11-26T10:00:05Z',
    ...overrides,
  };
}

it('opens single-entry live workspaces without a sidebar', async () => {
  const user = userEvent.setup();
  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    if (requestPath(input).startsWith('/api/system/status')) return Response.json(makeOpenStatus());
    return Response.json({ items: [], totalCount: 0 });
  });
  render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);

  const activity = within(screen.getByRole('navigation', { name: 'Workbench activity bar' }));
  const navButtons = activity.getAllByRole('button').filter((button) => button.getAttribute('aria-label')?.startsWith('Open '));
  expect(navButtons.at(-1)).toHaveAccessibleName('Open Instruments');
  expect(activity.getByRole('button', { name: 'Collapse system navigation' })).toBeInTheDocument();
  expect(activity.getByText('Laboratory')).toBeInTheDocument();
  expect(activity.getByText('Workflows')).toBeInTheDocument();
  expect(activity.getByText('Devices & System')).toBeInTheDocument();
  expect(screen.queryByRole('complementary', { name: 'Workspace navigation' })).not.toBeInTheDocument();
  for (const title of ['Acquisition History', 'Instruments', 'Status & Recovery', 'Standalone Measurement']) {
    const entry = activity.getByRole('button', { name: `Open ${title}` });
    await user.click(entry);
    expect(entry).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('tab', { name: title })).toHaveAttribute('aria-selected', 'true');
    expect(screen.queryByRole('complementary', { name: 'Workspace navigation' })).not.toBeInTheDocument();
  }
}, 15_000);

it('opens an independent historical document without changing the live scan or stop target', async () => {
  const user = userEvent.setup();
  const realtime = new FakeRealtimeClient();
  const history = makeAcquisition({ sampleLabel: 'Archive-01', instrumentId: 'instrument-archive' });
  const live = makeAcquisition({ acquisitionId: 'live-scan', sampleLabel: 'Live-01', state: 'Running',
    artifactId: null, coverageState: 'Partial', receivedPointCount: 2 });
  const file = {
    artifactId: history.artifactId!, formatId: 'SP', contentSha256: 'previous-sha256', fileName: 'original.sp',
    downloadUrl: '/api/acquisitions/original/sp', byteLength: 100, isPartial: false, pointCount: 51,
    createdAtUtc: history.createdAtUtc,
  };
  const apiClient: FlowPilotApiClient = {
    getSystemStatus: vi.fn(async () => makeOpenStatus()),
    listAcquisitions: vi.fn(async () => ({ items: [history, live], totalCount: 2 })),
    getAcquisition: vi.fn(async (id) => id === live.acquisitionId ? live : history),
    getSpectrum: vi.fn(async (acquisitionId) => ({ acquisitionId, artifactId: null, isPartial: true,
      pointCount: 1, xUnit: 'nm', yUnit: 'A', points: [{ wavelengthNm: 540, signalValue: 0.3 }] })),
    getArtifactInfo: vi.fn(async () => file),
    startAcquisition: vi.fn(async () => live),
    stopAcquisition: vi.fn(async () => undefined),
    confirmRecovery: vi.fn(async () => undefined),
    rebuildInstrumentSession: vi.fn(async () => ({ accepted: false, succeeded: false, connectionSessionId: null,
      connectionGeneration: 1, instrumentLinkState: 'CONNECTED', detail: null })),
  };

  render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
  await waitFor(() => expect(realtime.subscribedAcquisitions).toContain(live.acquisitionId));
  await user.click(screen.getByRole('button', { name: 'Open Acquisition History' }));
  await screen.findByRole('heading', { name: 'Acquisition History', level: 1 }, { timeout: 5_000 });
  await user.click(await screen.findByRole('button', { name: 'Archive-01' }, { timeout: 5_000 }));
  expect(await screen.findByRole('heading', { name: 'Archive-01', level: 1 })).toBeInTheDocument();
  await waitFor(() => expect(screen.getByRole('link', { name: 'Download .sp' })).toHaveAttribute('href', file.downloadUrl));
  expect(realtime.subscribedAcquisitions).not.toContain(history.acquisitionId);

  const openHistory = screen.getByRole('button', { name: 'Open Acquisition History' });
  expect(openHistory).toHaveAttribute('aria-pressed', 'true');
  expect(screen.queryByRole('complementary', { name: 'Workspace navigation' })).not.toBeInTheDocument();
  await user.click(openHistory);
  expect(screen.getByRole('tab', { name: 'Acquisition History' })).toHaveAttribute('aria-selected', 'true');
  expect(screen.getByRole('tab', { name: 'Archive-01' })).toBeInTheDocument();

  await user.click(screen.getByRole('tab', { name: 'Standalone Measurement' }));
  await user.click(screen.getByRole('button', { name: 'Stop scan' }));
  expect(apiClient.stopAcquisition).toHaveBeenCalledWith(live.acquisitionId, expect.any(String));
}, 12_000);

describe('Workbench acquisition', () => {
  it('keeps the newer instrument status when an earlier refresh completes out of order', async () => {
    const realtime = new FakeRealtimeClient();
    const previous = {
      ...makeOpenStatus(),
      instrumentId: 'instrument-a',
      currentInstrument: { displayName: 'Instrument A', serialNumber: 'SERIAL-A' },
    };
    const next = {
      ...makeOpenStatus(),
      instrumentId: 'instrument-b',
      currentInstrument: { displayName: 'Instrument B', serialNumber: 'SERIAL-B' },
    };
    let status = previous;
    let delayNext = false;
    let releasePrevious: ((response: Response) => void) | undefined;
    const response = (body: unknown) => Response.json(body);
    const fetchImpl = vi.fn<typeof fetch>(async (input) => {
      if (requestPath(input).startsWith('/api/system/status')) {
        if (delayNext) {
          delayNext = false;
          return new Promise<Response>((resolve) => { releasePrevious = resolve; });
        }
        return response(status);
      }
      return response({ items: [], totalCount: 0 });
    });
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={realtime} />);
    await screen.findByRole('button', { name: 'Instrument A · SERIAL-A' });
    await waitFor(() => {
      const statusCalls = fetchImpl.mock.calls.filter(([url]) => requestPath(url).startsWith('/api/system/status'));
      expect(statusCalls).toHaveLength(2);
    });

    const changed = {
      instrumentId: 'instrument-b', gateState: 'Open', reason: null, timestampUtc: '2026-12-02T00:00:00Z',
    };
    delayNext = true;
    act(() => realtime.emitSystemStatusChanged(changed));
    await waitFor(() => expect(releasePrevious).toBeDefined());
    status = next;
    act(() => realtime.emitSystemStatusChanged(changed));
    await screen.findByRole('button', { name: 'Instrument B · SERIAL-B' });
    await act(async () => { releasePrevious?.(response(previous)); });
    expect(screen.getByRole('button', { name: 'Instrument B · SERIAL-B' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Instrument A · SERIAL-A' })).not.toBeInTheDocument();
  });

  it('keeps connected hardware visible when history fails because persistence is not configured', async () => {
    const user = userEvent.setup();
    const base = makeOpenStatus();
    const status: SystemStatusResponse = {
      ...base,
      canAcceptNewWork: false,
      serverPermit: {
        ...base.serverPermit,
        canAcceptNewWork: false,
        persistenceConfigured: false,
        gateState: 'PersistenceNotConfigured',
        runtimeVersion: null,
      },
    };
    const fetchImpl = vi.fn<typeof fetch>(async (input) => {
      if (requestPath(input).startsWith('/api/system/status')) {
        return Response.json(status);
      }
      return Response.json({
        title: 'Persistence not configured',
        detail: 'PostgreSQL persistence is not configured for FlowPilot.Server.',
      }, { status: 503 });
    });

    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);

    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Open Status & Recovery' }));
    expect(await screen.findByText('Online')).toBeInTheDocument();
    expect(await screen.findByText(/GA · S\/N L35-9901/)).toBeInTheDocument();
    expect(screen.getByText('host-1 (Gen 2/1)')).toBeInTheDocument();
    expect(screen.getByText(/Blocked \(Persistence not configured\)/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Open Acquisition History' }));
    expect(await screen.findByRole('alert', {}, { timeout: 5_000 })).toHaveTextContent(/PostgreSQL persistence is not configured/);
    expect(screen.queryByText('No acquisitions yet')).not.toBeInTheDocument();
  });

  it('marks failed status as unknown, blocks stale readiness, and recovers after manual resync', async () => {
    const user = userEvent.setup();
    let failStatus = false;
    const fetchImpl = vi.fn<typeof fetch>(async (input) => {
      if (requestPath(input).startsWith('/api/system/status')) {
        if (failStatus) {
          return Response.json({ title: 'Status unavailable', detail: 'Status query failed.' }, { status: 500 });
        }
        return Response.json(makeOpenStatus());
      }
      return Response.json({ items: [], totalCount: 0 });
    });
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Status & Recovery' }));
    await screen.findByText('Open (Ready)');

    failStatus = true;
    await user.click(screen.getByRole('button', { name: /Resync Authoritative State/i }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Status query failed.');
    expect(screen.getByText('Online')).toBeInTheDocument();
    expect(screen.queryByText(/GA · S\/N L35-9901/)).not.toBeInTheDocument();
    expect(screen.getAllByText('Unknown')).toHaveLength(2);
    await user.click(screen.getByRole('tab', { name: 'Standalone Measurement' }));
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();

    failStatus = false;
    await user.click(screen.getByRole('tab', { name: 'Status & Recovery' }));
    await user.click(screen.getByRole('button', { name: /Resync Authoritative State/i }));
    expect(await screen.findByText('Open (Ready)')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('streams real-time SignalR progress and discrete 2D spectrum, and supports Stop interaction', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();

    const runningAcq = makeAcquisition({
      acquisitionId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
      sampleLabel: 'Live-Wine-Sample',
      state: 'Armed',
      coverageState: 'None',
      receivedPointCount: 0,
      expectedPointCount: 26,
      artifactId: null,
      version: 1,
    });

    const interruptedAcq = makeAcquisition({
      ...runningAcq,
      state: 'Interrupted',
      coverageState: 'Partial',
      receivedPointCount: 3,
      artifactId: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
      version: 3,
    });

    let currentAcq: AcquisitionRecord | null = null;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: currentAcq ? [currentAcq] : [],
        totalCount: currentAcq ? 1 : 0,
      })),
      getAcquisition: vi.fn(async () => currentAcq ?? interruptedAcq),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: runningAcq.acquisitionId,
        artifactId: currentAcq?.artifactId ?? null,
        isPartial: true,
        pointCount: 3,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 599.94, signalValue: 0.12 },
          { wavelengthNm: 598.02, signalValue: 0.34 },
          { wavelengthNm: 595.99, signalValue: 0.27 },
        ],
      })),
      getArtifactInfo: vi.fn(async (): Promise<ArtifactInfo | null> =>
        currentAcq?.artifactId
          ? {
              artifactId: currentAcq.artifactId,
              formatId: 'Pki.Matchar.DSet.IDSet2D.v1',
              contentSha256: 'deadbeef0123456789abcdef',
              byteLength: 1024,
              isPartial: true,
              pointCount: 3,
              fileName: `${currentAcq.artifactId}.sp`,
              downloadUrl: `/api/acquisitions/${runningAcq.acquisitionId}/sp`,
              createdAtUtc: '2026-11-26T10:00:05Z',
            }
          : null,
      ),
      startAcquisition: vi.fn(async () => {
        currentAcq = runningAcq;
        return runningAcq;
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
    });

    const sampleInput = screen.getByLabelText(/Sample name/);
    await user.clear(sampleInput);
    await user.type(sampleInput, 'Live-Wine-Sample');
    await user.click(screen.getByRole('button', { name: 'Start scan' }));

    await waitFor(() => {
      expect(apiClient.startAcquisition).toHaveBeenCalledTimes(1);
    });

    // Emit live SignalR updates and discrete spectrum chunk points.
    await act(async () => {
      realtime.emitAcquisitionUpdated({
        acquisitionId: runningAcq.acquisitionId,
        instrumentId: 'inst-phoenix-1',
        state: 2, // Running
        stateName: 'Running',
        coverageState: 1, // Partial
        coverageStateName: 'Partial',
        receivedPointCount: 3,
        expectedPointCount: 26,
        artifactId: null,
        failureReason: null,
        sampleLabel: 'Live-Wine-Sample',
        version: 2,
        updatedAtUtc: '2026-11-26T10:00:02Z',
      });

      realtime.emitSpectrumChunkStaged({
        acquisitionId: runningAcq.acquisitionId,
        startIndex: 0,
        points: [
          { wavelengthNm: 599.94, signalValue: 0.12 },
          { wavelengthNm: 598.02, signalValue: 0.34 },
          { wavelengthNm: 595.99, signalValue: 0.27 },
        ],
        totalReceivedPoints: 3,
      });
    });

    expect(await screen.findByRole('img', { name: 'Spectrum plot, 3 data points' })).toBeInTheDocument();
    expect(screen.getByText('Live preview', { exact: true })).toBeInTheDocument();

    // Click Stop button while Running.
    const stopButton = screen.getByRole('button', { name: 'Stop scan' });
    expect(stopButton).toBeEnabled();
    await user.click(stopButton);
    expect(apiClient.stopAcquisition).toHaveBeenCalledWith(runningAcq.acquisitionId, expect.any(String));

    // Simulate settlement to Interrupted -> triggers authoritative resync.
    currentAcq = interruptedAcq;
    await act(async () => {
      realtime.emitAcquisitionUpdated({
        acquisitionId: interruptedAcq.acquisitionId,
        instrumentId: 'inst-phoenix-1',
        state: 5, // Interrupted
        stateName: 'Interrupted',
        coverageState: 1,
        coverageStateName: 'Partial',
        receivedPointCount: 3,
        expectedPointCount: 26,
        artifactId: interruptedAcq.artifactId,
        failureReason: null,
        sampleLabel: 'Live-Wine-Sample',
        version: 3,
        updatedAtUtc: '2026-11-26T10:00:05Z',
      });
    });

    await waitFor(() => {
      expect(screen.getByText('Recorded acquisition', { exact: true })).toBeInTheDocument();
      expect(screen.getByText(/deadbeef0123456789abcdef/i)).toBeInTheDocument();
    });
  });

  it('performs full authoritative HTTP GET resync on SignalR reconnect without losing persisted points', async () => {
    const realtime = new FakeRealtimeClient();
    const initialAcq = makeAcquisition({
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 1,
      expectedPointCount: 3,
      artifactId: null,
      version: 2,
    });
    const completedAcq = makeAcquisition({
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 3,
      expectedPointCount: 3,
      version: 5,
    });

    let phase: 'initial' | 'reconnected' = 'initial';

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: [phase === 'initial' ? initialAcq : completedAcq],
        totalCount: 1,
      })),
      getAcquisition: vi.fn(async () => (phase === 'initial' ? initialAcq : completedAcq)),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: initialAcq.acquisitionId,
        artifactId: phase === 'initial' ? null : completedAcq.artifactId,
        isPartial: phase === 'initial',
        pointCount: phase === 'initial' ? 1 : 3,
        xUnit: 'nm',
        yUnit: 'A',
        points:
          phase === 'initial'
            ? [{ wavelengthNm: 600.0, signalValue: 0.1 }]
            : [
                { wavelengthNm: 600.0, signalValue: 0.1 },
                { wavelengthNm: 550.0, signalValue: 0.5 },
                { wavelengthNm: 500.0, signalValue: 0.2 },
              ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => initialAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    await waitFor(() => {
      expect(screen.getByRole('img', { name: 'Spectrum plot, 1 data points' })).toBeInTheDocument();
    });

    const statusCallsBefore = vi.mocked(apiClient.getSystemStatus).mock.calls.length;
    const listCallsBefore = vi.mocked(apiClient.listAcquisitions).mock.calls.length;
    const spectrumCallsBefore = vi.mocked(apiClient.getSpectrum).mock.calls.length;

    // Simulate SignalR disconnect and reconnect after server persisted all 3 points.
    phase = 'reconnected';
    await act(async () => {
      realtime.emitReconnecting();
    });
    expect(screen.getByRole('button', { name: 'SignalR reconnecting' })).toBeInTheDocument();

    await act(async () => {
      realtime.emitReconnected();
    });

    await waitFor(() => {
      expect(vi.mocked(apiClient.getSystemStatus).mock.calls.length).toBeGreaterThan(statusCallsBefore);
      expect(vi.mocked(apiClient.listAcquisitions).mock.calls.length).toBeGreaterThan(listCallsBefore);
      expect(vi.mocked(apiClient.getSpectrum).mock.calls.length).toBeGreaterThan(spectrumCallsBefore);
      expect(screen.getByRole('img', { name: 'Spectrum plot, 3 data points' })).toBeInTheDocument();
    });
  });

  it('displays frozen MethodSnapshot, Artifact SHA-256 summary, and immutable .sp download link', async () => {
    const realtime = new FakeRealtimeClient();
    const acq = makeAcquisition();

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [acq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => acq),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: acq.acquisitionId,
        artifactId: acq.artifactId,
        isPartial: false,
        pointCount: 2,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600.0, signalValue: 0.15 },
          { wavelengthNm: 500.0, signalValue: 0.42 },
        ],
      })),
      getArtifactInfo: vi.fn(async () => ({
        artifactId: acq.artifactId!,
        formatId: 'Pki.Matchar.DSet.IDSet2D.v1',
        contentSha256: 'a1b2c3d4e5f60718293a4b5c6d7e8f90',
        byteLength: 4096,
        isPartial: false,
        pointCount: 51,
        fileName: `${acq.artifactId!}.sp`,
        downloadUrl: `/api/acquisitions/${acq.acquisitionId}/sp`,
        createdAtUtc: '2026-11-26T10:00:05Z',
      })),
      startAcquisition: vi.fn(async () => acq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    await waitFor(() => {
      expect(screen.getByText(/sha256-method-digest-abc123/i)).toBeInTheDocument();
      expect(screen.getByText(/a1b2c3d4e5f60718293a4b5c6d7e8f90/i)).toBeInTheDocument();
    });

    const downloadLink = screen.getByRole('link', { name: /Download \.sp/i });
    expect(downloadLink).toHaveAttribute('href', `/api/acquisitions/${acq.acquisitionId}/sp`);
    expect(downloadLink).toHaveAttribute('download');
  });

  it('submits PreSecurityTechnicalConfirmation and resyncs authoritative status to reopen scan acceptance', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    let confirmed = false;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => {
        if (!confirmed) {
          const base = makeOpenStatus(7);
          return {
            ...base,
            canAcceptNewWork: false,
            serverPermit: {
              ...base.serverPermit,
              canAcceptNewWork: false,
              gateState: 'BlockedOperatorConfirmation',
              gateReason: 'Restart reconciliation complete; operator confirmation required.',
              requiresOperatorConfirmation: true,
              canSubmitConfirmation: true,
              runtimeVersion: 7,
            },
          };
        }
        return makeOpenStatus(8);
      }),
      confirmRecovery: vi.fn(async () => {
        confirmed = true;
      }),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Open Status & Recovery' }));
    await screen.findByText(/PreSecurityTechnicalConfirmation Required/i);

    await user.type(screen.getByLabelText(/Operator Name/i), 'Alice');
    await user.type(screen.getByLabelText(/Confirmation Reason/i), 'Checked optics after restart');
    await user.click(screen.getByRole('button', { name: /Submit Confirmation/i }));

    await waitFor(() => {
      expect(apiClient.confirmRecovery).toHaveBeenCalledWith({
        instrumentId: 'inst-phoenix-1',
        operatorName: 'Alice',
        reason: 'Checked optics after restart',
        expectedRuntimeVersion: 7,
        confirmedOperationIds: [],
      });
      expect(screen.getByText(/Open \(Ready\)/i)).toBeInTheDocument();
    });
    await user.click(screen.getByRole('tab', { name: 'Standalone Measurement' }));
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
  });

  it('closes initial GET-to-SignalR-subscribe race via post-subscribe compensating HTTP resync', async () => {
    const realtime = new FakeRealtimeClient();
    const runningAcq = makeAcquisition({
      acquisitionId: 'cccccccc-cccc-cccc-cccc-cccccccccccc',
      sampleLabel: 'Race-Window-Scan',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 2,
      expectedPointCount: 5,
      artifactId: null,
      version: 2,
    });
    const completedAcq = makeAcquisition({
      ...runningAcq,
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 5,
      expectedPointCount: 5,
      artifactId: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
      version: 4,
    });

    let settledBeforeSubscribeFinishes = false;
    realtime.subscribeInstrument = vi.fn(async (instrumentId: string) => {
      realtime.subscribedInstruments.push(instrumentId);
      // Simulate scan completing on server AFTER initial GET but BEFORE SignalR group subscribe returns.
      settledBeforeSubscribeFinishes = true;
    });

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: [settledBeforeSubscribeFinishes ? completedAcq : runningAcq],
        totalCount: 1,
      })),
      getAcquisition: vi.fn(async () => (settledBeforeSubscribeFinishes ? completedAcq : runningAcq)),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: runningAcq.acquisitionId,
        artifactId: settledBeforeSubscribeFinishes ? completedAcq.artifactId : null,
        isPartial: !settledBeforeSubscribeFinishes,
        pointCount: settledBeforeSubscribeFinishes ? 5 : 2,
        xUnit: 'nm',
        yUnit: 'A',
        points: settledBeforeSubscribeFinishes
          ? [
              { wavelengthNm: 600, signalValue: 0.1 },
              { wavelengthNm: 599, signalValue: 0.2 },
              { wavelengthNm: 598, signalValue: 0.3 },
              { wavelengthNm: 597, signalValue: 0.2 },
              { wavelengthNm: 596, signalValue: 0.1 },
            ]
          : [
              { wavelengthNm: 600, signalValue: 0.1 },
              { wavelengthNm: 599, signalValue: 0.2 },
            ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => runningAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    // Even with zero SignalR events emitted, the post-subscribe compensating GET brings UI to Completed (5 pts).
    await waitFor(() => {
      expect(screen.getByRole('img', { name: 'Spectrum plot, 5 data points' })).toBeInTheDocument();
      expect(screen.getAllByText(/^Completed$/i).length).toBeGreaterThanOrEqual(1);
    });
  });

  it('refreshes two-zone gate bar when SystemStatusChanged fires for DeviceHost independent block', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    let hostBlocked = false;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => {
        const base = makeOpenStatus(4);
        if (!hostBlocked) {
          return base;
        }
        return {
          ...base,
          canAcceptNewWork: false,
          serverPermit: {
            ...base.serverPermit,
            canAcceptNewWork: true,
            canSubmitConfirmation: false,
            latestConfirmation: {
              confirmationId: 'conf-4',
              operatorName: 'Dr. Lin',
              reason: 'Confirmed earlier',
              resultingRuntimeVersion: 4,
              confirmedAtUtc: '2026-11-28T03:10:00Z',
            },
          },
          deviceHostReadiness: {
            ...base.deviceHostReadiness,
            instrumentLinkState: 'OFFLINE_RETRYING',
            canExecuteNewScan: false,
            blockingReasons: [
              {
                code: 'INSTRUMENT_OFFLINE',
                summary: 'Instrument is offline; DeviceHost is retrying connection.',
                nextStep: 'Check Phoenix Mainboard power and Ethernet/TCP connectivity.',
              },
            ],
          },
        };
      }),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    hostBlocked = true;
    await act(async () => {
      realtime.emitSystemStatusChanged({
        instrumentId: 'inst-phoenix-1',
        gateState: 'Open',
        reason: 'Instrument offline',
        timestampUtc: '2026-11-28T03:11:00Z',
      });
    });

    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled());
    await user.click(screen.getByRole('button', { name: 'Open Status & Recovery' }));
    expect(await screen.findByText(/Server confirmation is recorded; no need to submit again\. Follow the DeviceHost next step below/)).toBeInTheDocument();
    expect(screen.getByText('INSTRUMENT_OFFLINE')).toBeInTheDocument();
  });

  it('rebuilds instrument session via lightweight confirmation and resyncs authoritative status', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    let rebuilt = false;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => {
        const base = makeOpenStatus(6);
        if (rebuilt) {
          return {
            ...base,
            deviceHostReadiness: {
              ...base.deviceHostReadiness,
              connectionSessionId: 'conn-rebuilt-2',
              connectionGeneration: 2,
              instrumentLinkState: 'CONNECTED',
              canExecuteNewScan: true,
              blockingReasons: [],
            },
          };
        }
        return {
          ...base,
          canAcceptNewWork: false,
          deviceHostReadiness: {
            ...base.deviceHostReadiness,
            instrumentLinkState: 'POLLING_TIMEOUT_HOLD',
            canExecuteNewScan: false,
            blockingReasons: [
              {
                code: 'INSTRUMENT_POLLING_TIMEOUT_HOLD',
                summary: 'Instrument polling timed out while TCP connection remained open; execution is held.',
                nextStep: 'Inspect the active or interrupted scan evidence and rebuild the instrument session if needed.',
              },
            ],
          },
        };
      }),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => {
        rebuilt = true;
        return {
          accepted: true,
          succeeded: true,
          connectionSessionId: 'conn-rebuilt-2',
          connectionGeneration: 2,
          instrumentLinkState: 'CONNECTED',
          detail: 'Instrument session rebuilt',
        };
      }),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    await user.click(screen.getByRole('button', { name: 'Open Status & Recovery' }));
    await screen.findByText('POLLING_TIMEOUT_HOLD');

    await user.click(screen.getByRole('button', { name: 'Rebuild instrument session' }));
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Confirm rebuild' }));

    await waitFor(() => {
      expect(apiClient.rebuildInstrumentSession).toHaveBeenCalledTimes(1);
      expect(screen.getByText('Open (Ready)')).toBeInTheDocument();
    });
    await user.click(screen.getByRole('tab', { name: 'Standalone Measurement' }));
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
  });

  it('shows prominent historical Unknown banner with confirmation operator and timestamp in AcquisitionDetailPanel', async () => {
    const realtime = new FakeRealtimeClient();
    const unknownAcq = makeAcquisition({
      acquisitionId: 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee',
      sampleLabel: 'Merlot-Unknown-History',
      state: 'Unknown',
      coverageState: 'Partial',
      receivedPointCount: 12,
      expectedPointCount: 51,
      failureReason: 'DeviceHost crashed during scan read',
      recoveryConfirmation: {
        confirmationId: 'ffffffff-ffff-ffff-ffff-ffffffffffff',
        operatorName: 'Dr. Lin',
        reason: 'Verified chamber and preserved partial .sp',
        confirmedAtUtc: '2026-11-28T04:15:00Z',
      },
    });

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(9)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [unknownAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => unknownAcq),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: unknownAcq.acquisitionId,
        artifactId: unknownAcq.artifactId,
        isPartial: true,
        pointCount: 2,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600, signalValue: 0.15 },
          { wavelengthNm: 598, signalValue: 0.22 },
        ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => unknownAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);

    const banner = await screen.findByRole('note', { name: /Historical Unknown Evidence/i });
    expect(banner).toHaveTextContent(/Unknown/i);
    expect(banner).toHaveTextContent(/Dr\. Lin/);
    expect(banner).toHaveTextContent(/Verified chamber and preserved partial \.sp/);
  });

  it('keeps scan locked when idempotency-key lookup returns 404, recovers completed scan, and rotates key on next scan', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    const completedAcq = makeAcquisition({
      acquisitionId: '99999999-9999-9999-9999-999999999999',
      sampleLabel: 'Recovered-After-Timeout',
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 3,
      expectedPointCount: 3,
    });
    const nextLiveAcq = makeAcquisition({
      acquisitionId: '88888888-8888-8888-8888-888888888888',
      sampleLabel: 'Next-Fresh-Scan',
      state: 'Running',
      coverageState: 'None',
      receivedPointCount: 0,
      expectedPointCount: 51,
      artifactId: null,
    });

    let lookupPhase: 'not-found' | 'found' = 'not-found';
    let scanPersisted = false;
    let startCount = 0;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: scanPersisted ? [completedAcq] : [],
        totalCount: scanPersisted ? 1 : 0,
      })),
      getAcquisition: vi.fn(async () => completedAcq),
      getAcquisitionByIdempotencyKey: vi.fn(async () => {
        if (lookupPhase === 'not-found') {
          return null;
        }
        return completedAcq;
      }),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: completedAcq.acquisitionId,
        artifactId: completedAcq.artifactId,
        isPartial: false,
        pointCount: 3,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600, signalValue: 0.2 },
          { wavelengthNm: 550, signalValue: 0.4 },
          { wavelengthNm: 500, signalValue: 0.1 },
        ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => {
        startCount += 1;
        if (startCount === 1) {
          scanPersisted = true;
          throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
        }
        return nextLiveAcq;
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    // 1. POST times out and first lookup returns 404 -> must remain locked (must NOT unlock on 404).
    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    const reconcileBtn = await screen.findByRole('button', { name: 'Reconcile original request' });
    expect(screen.getByRole('button', { name: 'Retry with original key' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    expect(apiClient.startAcquisition).toHaveBeenCalledTimes(1);

    // 2. Subsequent lookup finds the committed Completed acquisition -> unlocks and renders authoritative data.
    lookupPhase = 'found';
    await user.click(reconcileBtn);

    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Reconcile original request' })).not.toBeInTheDocument();
      expect(screen.getByRole('img', { name: 'Spectrum plot, 3 data points' })).toBeInTheDocument();
      expect(screen.getByText('Recorded acquisition', { exact: true })).toBeInTheDocument();
    });
    expect(screen.queryByText('Live preview')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();

    // 3. Starting another scan with identical parameters rotates to a fresh idempotencyKey.
    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    await waitFor(() => expect(apiClient.startAcquisition).toHaveBeenCalledTimes(2));
    const firstKey = vi.mocked(apiClient.startAcquisition).mock.calls[0][0].idempotencyKey;
    const secondKey = vi.mocked(apiClient.startAcquisition).mock.calls[1][0].idempotencyKey;
    expect(firstKey).toBeTruthy();
    expect(secondKey).toBeTruthy();
    expect(secondKey).not.toBe(firstKey);
  });

  it('clears stale instrument selection error only when authoritative status confirms CONNECTED target, and keeps real 409 connection failures visible', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    let activeInstrumentId: string = 'inst-a';
    let linkState: 'CONNECTED' | 'OFFLINE_RETRYING' = 'CONNECTED';
    let selectMode: 'timeout-connected' | 'timeout-offline' | 'reject-409' = 'timeout-connected';

    const instruments = [
      {
        instrumentId: 'inst-a',
        displayName: 'Instrument A',
        model: 'GA',
        serialNumber: 'SN-A',
        host: '127.0.0.1',
        port: 5001,
        isEnabled: true,
        hasConnectionDetails: true,
        canConnect: true,
      },
      {
        instrumentId: 'inst-b',
        displayName: 'Instrument B',
        model: 'GA',
        serialNumber: 'SN-B',
        host: '127.0.0.1',
        port: 5002,
        isEnabled: true,
        hasConnectionDetails: true,
        canConnect: true,
      },
    ];

    const apiClient: FlowPilotApiClient = {
      instruments: {
        list: vi.fn(async () => instruments),
        select: vi.fn(async (id) => {
          activeInstrumentId = id ?? 'inst-a';
          if (selectMode === 'reject-409') {
            linkState = 'OFFLINE_RETRYING';
            throw new ApiError(409, 'InstrumentConnectionFailed', 'Instrument B failed to connect.');
          }
          linkState = selectMode === 'timeout-connected' ? 'CONNECTED' : 'OFFLINE_RETRYING';
          throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
        }),
        register: vi.fn(async () => instruments[0]),
        update: vi.fn(async () => instruments[0]),
        testConnection: vi.fn(),
        setDefault: vi.fn(),
        archive: vi.fn(),
      },
      getSystemStatus: vi.fn(async () => {
        const base = makeOpenStatus();
        return {
          ...base,
          instrumentId: activeInstrumentId,
          instrumentSelection: { activeInstrumentId, lastInstrumentId: activeInstrumentId },
          currentInstrument: {
            displayName: activeInstrumentId === 'inst-b' ? 'Instrument B' : 'Instrument A',
            serialNumber: activeInstrumentId === 'inst-b' ? 'SN-B' : 'SN-A',
          },
          deviceHostReadiness: {
            ...base.deviceHostReadiness,
            instrumentLinkState: linkState,
          },
        };
      }),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: false,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await user.click(screen.getByRole('button', { name: 'Open Instruments' }));
    // Case 1: Timeout where server finished switching AND InstrumentLinkState is CONNECTED -> error clears.
    await user.click(await screen.findByRole('button', { name: 'Connect Instrument B' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Instrument B · SN-B' })).toBeInTheDocument();
    });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    // Case 2: Timeout where ID persisted as inst-a, but linkState is OFFLINE_RETRYING -> error stays visible.
    selectMode = 'timeout-offline';
    await user.click(screen.getByRole('button', { name: 'Connect Instrument A' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Instrument A · SN-A' })).toBeInTheDocument();
    });
    expect(screen.getByRole('alert')).toHaveTextContent(/timeout/);

    // Case 3: Confirmed 409 InstrumentConnectionFailed keeping inst-b -> real error MUST stay visible.
    selectMode = 'reject-409';
    await user.click(screen.getByRole('button', { name: 'Connect Instrument B' }));
    await waitFor(() => {
      expect(screen.getByRole('alert')).toHaveTextContent(/Instrument B failed to connect/);
    });
  });

  it('keeps pending scan locked when same-key retry receives 409 CurrentInstrumentChanged and reconciles by original key', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    const committedAcq = makeAcquisition({
      acquisitionId: '77777777-7777-7777-7777-777777777777',
      sampleLabel: 'Switched-Instrument-Committed',
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 2,
      expectedPointCount: 2,
    });

    let lookupPhase: 'not-found' | 'found' = 'not-found';
    let calls = 0;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: lookupPhase === 'found' ? [committedAcq] : [],
        totalCount: lookupPhase === 'found' ? 1 : 0,
      })),
      getAcquisition: vi.fn(async () => committedAcq),
      getAcquisitionByIdempotencyKey: vi.fn(async () => (lookupPhase === 'found' ? committedAcq : null)),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: committedAcq.acquisitionId,
        artifactId: committedAcq.artifactId,
        isPartial: false,
        pointCount: 2,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600, signalValue: 0.25 },
          { wavelengthNm: 500, signalValue: 0.45 },
        ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => {
        calls += 1;
        if (calls === 1) {
          throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
        }
        throw new ApiError(409, 'CurrentInstrumentChanged', 'The current instrument has changed.');
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    const retryBtn = await screen.findByRole('button', { name: 'Retry with original key' });
    const firstKey = vi.mocked(apiClient.startAcquisition).mock.calls[0][0].idempotencyKey!;

    // Retry gets 409 CurrentInstrumentChanged while lookup still returns 404 -> lock & key MUST remain!
    await user.click(retryBtn);
    await waitFor(() => expect(apiClient.startAcquisition).toHaveBeenCalledTimes(2));
    expect(vi.mocked(apiClient.startAcquisition).mock.calls[1][0].idempotencyKey).toBe(firstKey);
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    expect(screen.getByText(firstKey)).toBeInTheDocument();

    // Once lookup finds the committed acquisition on the original instrument, reconcile unlocks cleanly.
    lookupPhase = 'found';
    await user.click(screen.getByRole('button', { name: 'Reconcile original request' }));
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Reconcile original request' })).not.toBeInTheDocument();
      expect(screen.getByRole('img', { name: 'Spectrum plot, 2 data points' })).toBeInTheDocument();
    });
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
  });

  it('does not downgrade a Completed acquisition or double-increment totalCount when late key lookup returns an older Running snapshot', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    const runningSnapshot = makeAcquisition({
      acquisitionId: '66666666-6666-6666-6666-666666666666',
      sampleLabel: 'Late-Lookup-Scan',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 1,
      expectedPointCount: 3,
      artifactId: null,
      version: 2,
    });
    const completedSnapshot = makeAcquisition({
      ...runningSnapshot,
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 3,
      expectedPointCount: 3,
      artifactId: '44444444-4444-4444-4444-444444444444',
      version: 5,
    });

    let completedOnServer = false;
    let resolveLateLookup: ((acq: AcquisitionRecord) => void) | undefined;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({
        items: completedOnServer ? [completedSnapshot] : [],
        totalCount: completedOnServer ? 1 : 0,
      })),
      getAcquisition: vi.fn(async () => completedSnapshot),
      getAcquisitionByIdempotencyKey: vi.fn(
        () =>
          new Promise<AcquisitionRecord | null>((resolve) => {
            resolveLateLookup = resolve;
          }),
      ),
      getSpectrum: vi.fn(async (): Promise<AcquisitionSpectrumResult> => ({
        acquisitionId: completedSnapshot.acquisitionId,
        artifactId: completedSnapshot.artifactId,
        isPartial: false,
        pointCount: 3,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600, signalValue: 0.2 },
          { wavelengthNm: 550, signalValue: 0.4 },
          { wavelengthNm: 500, signalValue: 0.1 },
        ],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => {
        throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    await waitFor(() => expect(resolveLateLookup).toBeDefined());

    // Authoritative resync already sees Completed (version 5) before the late lookup resolves with Running (version 2).
    completedOnServer = true;
    await act(async () => {
      resolveLateLookup?.(runningSnapshot);
    });

    await waitFor(() => {
      expect(screen.getByRole('img', { name: 'Spectrum plot, 3 data points' })).toBeInTheDocument();
      expect(screen.getByText('Recorded acquisition', { exact: true })).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
    });
    expect(screen.queryByText('Live preview')).not.toBeInTheDocument();
    expect(screen.getAllByText(/^Completed$/i).length).toBeGreaterThanOrEqual(1);
  });

  it('preserves pending scan lock across remount/refresh and reconciles read-only without replaying POST', async () => {
    const user = userEvent.setup();
    const completedAcq = makeAcquisition({
      acquisitionId: '55555555-5555-5555-5555-555555555555',
      sampleLabel: 'Recovered-After-Refresh',
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 2,
      expectedPointCount: 2,
    });

    const firstApiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => completedAcq),
      getAcquisitionByIdempotencyKey: vi.fn(async () => null),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: completedAcq.acquisitionId,
        artifactId: null,
        isPartial: false,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => {
        throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    const firstRender = render(<Workbench apiClient={firstApiClient} realtimeClient={new FakeRealtimeClient()} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    await screen.findByRole('button', { name: 'Reconcile original request' });
    const persistedKey = vi.mocked(firstApiClient.startAcquisition).mock.calls[0][0].idempotencyKey!;

    // Simulate browser refresh: unmount and mount a fresh Workbench instance.
    firstRender.unmount();

    let lookupFound = false;
    const secondApiClient: FlowPilotApiClient = {
      ...firstApiClient,
      listAcquisitions: vi.fn(async () => ({
        items: lookupFound ? [completedAcq] : [],
        totalCount: lookupFound ? 1 : 0,
      })),
      getAcquisitionByIdempotencyKey: vi.fn(async () => (lookupFound ? completedAcq : null)),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: completedAcq.acquisitionId,
        artifactId: completedAcq.artifactId,
        isPartial: false,
        pointCount: 2,
        xUnit: 'nm',
        yUnit: 'A',
        points: [
          { wavelengthNm: 600, signalValue: 0.3 },
          { wavelengthNm: 500, signalValue: 0.5 },
        ],
      })),
      startAcquisition: vi.fn(async () => completedAcq),
    };

    render(<Workbench apiClient={secondApiClient} realtimeClient={new FakeRealtimeClient()} />);

    // Must verify by original idempotencyKey without replaying POST, and remain locked while 404.
    await waitFor(() => {
      expect(secondApiClient.getAcquisitionByIdempotencyKey).toHaveBeenCalledWith(persistedKey);
    });
    expect(secondApiClient.startAcquisition).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    expect(screen.getByText(persistedKey)).toBeInTheDocument();

    lookupFound = true;
    await user.click(screen.getByRole('button', { name: 'Reconcile original request' }));
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Reconcile original request' })).not.toBeInTheDocument();
      expect(screen.getByRole('img', { name: 'Spectrum plot, 2 data points' })).toBeInTheDocument();
    });
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
  }, 12_000);

  it('persists idempotency key before first POST settles so remounting mid-flight reconciles by the same key without replaying POST', async () => {
    const user = userEvent.setup();

    const firstApiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getAcquisitionByIdempotencyKey: vi.fn(async () => null),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: false,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(() => new Promise<AcquisitionRecord>(() => {})),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    const firstRender = render(<Workbench apiClient={firstApiClient} realtimeClient={new FakeRealtimeClient()} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    await user.click(screen.getByRole('button', { name: 'Start scan' }));
    await waitFor(() => expect(firstApiClient.startAcquisition).toHaveBeenCalledTimes(1));

    const submittingButton = screen.getByRole('button', { name: 'Accepting…' });
    expect(submittingButton).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Reconcile original request' })).not.toBeInTheDocument();

    const inFlightKey = vi.mocked(firstApiClient.startAcquisition).mock.calls[0][0].idempotencyKey!;

    // Simulate browser refresh before the first POST receives a response.
    firstRender.unmount();

    const secondApiClient: FlowPilotApiClient = {
      ...firstApiClient,
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisitionByIdempotencyKey: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
    };

    render(<Workbench apiClient={secondApiClient} realtimeClient={new FakeRealtimeClient()} />);

    await waitFor(() => {
      expect(secondApiClient.getAcquisitionByIdempotencyKey).toHaveBeenCalledWith(inFlightKey);
    });
    expect(secondApiClient.startAcquisition).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeDisabled();
    expect(screen.getByText(inFlightKey)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reconcile original request' })).toBeInTheDocument();
  }, 12_000);

  it('clears persisted pending scan key after an explicit 4xx rejection', async () => {
    const user = userEvent.setup();

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeOpenStatus(5)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getAcquisitionByIdempotencyKey: vi.fn(async () => null),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: false,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => {
        throw new ApiError(409, 'ActiveAcquisitionExists', 'Another scan is already active');
      }),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={new FakeRealtimeClient()} />);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled());

    await user.click(screen.getByRole('button', { name: 'Start scan' }));

    await waitFor(() => {
      expect(screen.getByText(/ActiveAcquisitionExists/)).toBeInTheDocument();
    });
    expect(sessionStorage.getItem(PENDING_SCAN_STORAGE_KEY)).toBeNull();
    expect(screen.getByRole('button', { name: 'Start scan' })).toBeEnabled();
  });

  it('clears stale timeout error even when SignalR already updated target instrument to CONNECTED before HTTP select timed out', async () => {
    const user = userEvent.setup();
    const realtime = new FakeRealtimeClient();
    let activeInstrumentId = 'inst-a';
    const instruments = [
      {
        instrumentId: 'inst-a',
        displayName: 'Instrument A',
        model: 'GA',
        serialNumber: 'SN-A',
        host: '127.0.0.1',
        port: 5001,
        isEnabled: true,
        hasConnectionDetails: true,
        canConnect: true,
      },
      {
        instrumentId: 'inst-b',
        displayName: 'Instrument B',
        model: 'GA',
        serialNumber: 'SN-B',
        host: '127.0.0.1',
        port: 5002,
        isEnabled: true,
        hasConnectionDetails: true,
        canConnect: true,
      },
    ];

    const apiClient: FlowPilotApiClient = {
      instruments: {
        list: vi.fn(async () => instruments),
        select: vi.fn(async (id) => {
          activeInstrumentId = id ?? 'inst-a';
          // SignalR pushes status update BEFORE HTTP select rejects with timeout.
          realtime.emitSystemStatusChanged({
            instrumentId: activeInstrumentId,
            gateState: 'Open',
            reason: null,
            timestampUtc: '2026-12-04T08:00:00Z',
          });
          await Promise.resolve();
          await Promise.resolve();
          throw new TransportError('timeout', new DOMException('Timed out', 'TimeoutError'));
        }),
        register: vi.fn(async () => instruments[0]),
        update: vi.fn(async () => instruments[0]),
        testConnection: vi.fn(),
        setDefault: vi.fn(),
        archive: vi.fn(),
      },
      getSystemStatus: vi.fn(async () => ({
        ...makeOpenStatus(),
        instrumentId: activeInstrumentId,
        instrumentSelection: { activeInstrumentId, lastInstrumentId: activeInstrumentId },
        currentInstrument: {
          displayName: activeInstrumentId === 'inst-b' ? 'Instrument B' : 'Instrument A',
          serialNumber: activeInstrumentId === 'inst-b' ? 'SN-B' : 'SN-A',
        },
      })),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(async () => makeAcquisition()),
      getSpectrum: vi.fn(async () => ({
        acquisitionId: '11111111-1111-1111-1111-111111111111',
        artifactId: null,
        isPartial: false,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => makeAcquisition()),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'conn-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    render(<Workbench apiClient={apiClient} realtimeClient={realtime} />);
    await user.click(screen.getByRole('button', { name: 'Open Instruments' }));
    await user.click(await screen.findByRole('button', { name: 'Connect Instrument B' }));

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Instrument B · SN-B' })).toBeInTheDocument();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    });
  });
});

it('saves and reopens the live Chianti draft, configures method/config, locates server rejection, and keeps stale local edits', async () => {
  const user = userEvent.setup();
  const methodRev1 = '11111111-1111-1111-1111-111111111101';
  const methodRevisions = [
    {
      revisionId: methodRev1,
      methodId: '22222222-2222-2222-2222-222222222201',
      methodCode: 'CHIANTI-VIS',
      methodName: 'Chianti 可见光方法',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 1,
      parameters: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1,
        uvLampEnabled: false,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 340,
      },
      effectiveLampSwitchWavelengthNm: null,
      expectedPointCount: 401,
      scanSpeedNmPerMin: 960,
      resultUnit: 'A',
      publishedAtUtc: '2026-12-04T00:00:00Z',
      methodType: 'Scan',
    },
  ];
  const processingConfigs = [
    { configId: 'wine-colour-intensity/v1', displayName: '红酒色强 (v1)', formulaRevision: 'wine-colour-intensity/v1', outputUnit: 'Abs', referencePathLengthMm: 10 },
    { configId: 'wine-hue/v1', displayName: '红酒色调 (v1)', formulaRevision: 'wine-hue/v1', outputUnit: '1', referencePathLengthMm: 10 },
  ];
  let draft: WorkflowDraftResponse = {
    version: 1,
    definition: structuredClone(chiantiDefinition),
    positions: { scan: { x: 236, y: 0 } },
    latestRevision: null,
  };
  const revisionId = '6fafb71f-8b04-4c76-83d7-eeefaf0137a6';
  const invalid = {
    code: 'InvalidWorkflowDefinition',
    issues: [{ code: 'MethodRevisionRequired', nodeId: 'scan', message: '请为「可见光扫描」选择已发布的采集方法修订。' }],
  };
  const scanMethodValue = () => {
    const node = draft.definition.nodes.find((n) => n.typeId === 'measurement.scan');
    return node?.typeId === 'measurement.scan' ? node.config.methodRevisionId : null;
  };
  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/methods/revisions') return Response.json(methodRevisions);
    if (path === '/api/scientific-calculations/configs') return Response.json(processingConfigs);
    if (path === '/api/workflows/chianti/draft' && request.method === 'GET') return Response.json(draft);
    if (path === '/api/workflows/chianti/draft' && request.method === 'PUT') {
      const { expectedVersion, ...content } = await request.json() as
        WorkflowContent & { expectedVersion: number };
      if (expectedVersion !== draft.version) {
        return Response.json({ code: 'WorkflowDraftVersionConflict', currentVersion: draft.version }, { status: 409 });
      }
      draft = { ...draft, ...content, version: draft.version + 1 };
      return Response.json(draft);
    }
    if (path === '/api/workflows/chianti/validate') {
      const definition = await request.json() as WorkflowContent['definition'];
      const scan = definition.nodes.find((node) => node.typeId === 'measurement.scan');
      return scan?.typeId === 'measurement.scan' && !scan.config.methodRevisionId
        ? Response.json(invalid, { status: 400 })
        : Response.json({ issues: [] });
    }
    if (path === '/api/workflows/chianti/revisions') {
      expect(await request.json()).toEqual({ expectedVersion: draft.version });
      if (!scanMethodValue()) return Response.json(invalid, { status: 400 });
      const revision = {
        revisionId, definitionId: draft.definition.definitionId, revisionNumber: 1,
        draftVersion: draft.version, publishedAtUtc: '2026-12-04T00:00:00Z',
      };
      draft = { ...draft, latestRevision: revision };
      return Response.json(revision, { status: 201 });
    }
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);

  const open = async () => {
    const workbench = render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Designer' }));
    const field = await screen.findByRole('combobox', { name: 'Published acquisition method' }, { timeout: 5_000 });
    return { field, unmount: workbench.unmount };
  };
  const selectMethodAndSave = async (value: string, nextVersion: number) => {
    await user.click(screen.getByRole('combobox', { name: 'Published acquisition method' }));
    await user.click(await screen.findByRole('option', {
      name: value ? /Chianti 可见光方法/ : 'Select a published method revision',
    }));
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft version ' + nextVersion)).toBeInTheDocument();
  };

  try {
    const original = await open();
    await selectMethodAndSave(methodRev1, 2);
    original.unmount();

    const reopened = await open();
    expect(reopened.field).toHaveTextContent('Chianti 可见光方法');
    await selectMethodAndSave('', 3);
    await user.click(screen.getByRole('button', { name: 'Publish revision' }));
    expect(await screen.findByText('Workflow definition needs corrections.')).toBeInTheDocument();
    expect(await screen.findByText('请为「可见光扫描」选择已发布的采集方法修订。')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Publish revision' })).toBeDisabled();
    const validation = screen.getByRole('tabpanel', { name: /Validation/ });
    await user.click(within(validation).getByRole('button', { name: /Locate · Visible scan/ }));
    expect(screen.getByRole('combobox', { name: 'Published acquisition method' })).toHaveFocus();

    await selectMethodAndSave(methodRev1, 4);
    await user.click(screen.getByRole('button', { name: 'Publish revision' }));
    expect(await screen.findByText('Published V1')).toHaveAttribute('title', revisionId);

    draft = { ...draft, version: 5 };
    await user.click(screen.getByRole('combobox', { name: 'Published acquisition method' }));
    await user.click(await screen.findByRole('option', { name: 'Select a published method revision' }));
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft version conflict. Server has version 5; local changes are preserved.')).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Published acquisition method' })).toHaveTextContent('Select a published method revision');
    expect(scanMethodValue()).toBe(methodRev1);
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);

it.each([false, true])('reopens the Chianti run, confirms preparation (dynamic fields: %s), and renders /results traceability', async (dynamicFields) => {
  const user = userEvent.setup();
  const sample = { sampleId: 'e6f8f642-dd2d-4d71-a565-111111111111', name: 'Chianti 1' };
  const revision = {
    revisionId: 'e6f8f642-dd2d-4d71-a565-222222222222', definitionId: 'chianti-colour-analysis',
    revisionNumber: 1, draftVersion: 1, publishedAtUtc: '2026-12-04T00:00:00Z',
  };
  const latest = { ...revision, revisionId: 'e6f8f642-dd2d-4d71-a565-333333333333', revisionNumber: 2, draftVersion: 2 };
  const methodRevId = '11111111-1111-1111-1111-111111111101';
  const scanStep = {
    id: 'scan',
    title: '可见光扫描',
    typeId: 'measurement.scan',
    typeVersion: '1.0.0',
    scan: {
      methodRevisionId: methodRevId,
      methodId: '22222222-2222-2222-2222-222222222201',
      methodCode: 'CHIANTI-VIS',
      methodName: 'Chianti 可见光方法',
      methodRevisionNumber: 1,
      startNm: 780,
      endNm: 380,
      intervalNm: 1,
      speedCode: 7,
      measurementMode: 'Absorbance',
      resultUnit: 'A',
      expectedPointCount: 401,
    },
  };
  const started = {
    runId: 'e6f8f642-dd2d-4d71-a565-444444444444', sample, revision, workflowTitle: 'Chianti 单样品色强分析',
    status: 'WaitingForPreparation', startedAtUtc: '2026-12-04T00:30:00Z',
    currentStep: { id: 'prepare', title: '制样确认', typeId: 'manual.confirm', typeVersion: '1.0.0' },
    preparation: { waitId: 'e6f8f642-dd2d-4d71-a565-555555555555', instruction: '清洗并装入 2 mm 比色皿。' },
  };
  const sampleRow = {
    analysisScopeId: started.runId,
    rowId: 'bcaee312-ea6f-4d68-9952-bd454930e9a1',
    fields: [{ name: 'PathLength', unit: 'mm' }, { name: 'Factor', unit: null }],
  };
  const wait = {
    ...started.preparation, nodeId: 'prepare', nodeTitle: '制样确认', role: 'preparation', sampleRow,
  };
  const waitingRun = dynamicFields ? { ...started, currentWait: wait, waits: [wait] } : started;
  const submittedFields = [{ name: 'PathLength', unit: 'mm', value: 1.25 }, { name: 'Factor', unit: null, value: 2 }];
  const confirmations: unknown[] = [];
  const completedSample = { sampleId: 'e6f8f642-dd2d-4d71-a565-666666666666', name: 'Chianti Completed' };
  const completedRunId = 'e6f8f642-dd2d-4d71-a565-777777777777';
  const completedRun = {
    runId: completedRunId, sample: completedSample, revision, workflowTitle: 'Chianti 单样品色强分析',
    status: 'Completed', startedAtUtc: '2026-12-04T00:10:00Z',
    currentStep: { id: 'register', title: '结果登记', typeId: 'result.register', typeVersion: '1.0.0' },
    preparation: null,
  };
  const completedResults = {
    runId: completedRunId,
    sample: completedSample,
    revision,
    workflowTitle: 'Chianti 单样品色强分析',
    registrationNodeId: 'register',
    registeredAtUtc: '2026-12-04T00:15:00Z',
    acquisitions: [{
      scanNodeId: 'scan',
      scanNodeTitle: '可见光扫描',
      acquisitionId: 'acq-1',
      requestId: 'req-1',
      operationId: 'op-1',
      instrumentId: 'inst-phoenix-1',
      artifactId: 'art-spec-1',
      receivedPointCount: 401,
      expectedPointCount: 401,
      methodSnapshot: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        expectedPointCount: 401,
        actionType: 'PassiveScan',
        actionVersion: 1,
        semanticDigest: 'digest-1',
        methodCode: 'CHIANTI-VIS',
        methodName: 'Chianti 可见光方法',
        methodRevisionId: methodRevId,
        methodRevisionNumber: 1,
        measurementMode: 'Absorbance',
        resultUnit: 'A',
        slitBandwidthNm: 1,
      },
    }],
    results: [{
      calculationNodeId: 'colour',
      calculationNodeTitle: '色强计算',
      calculationId: 'calc-1',
      input: {
        artifactId: 'art-spec-1',
        acquisitionId: 'acq-1',
        operationId: 'op-1',
        contentSha256: 'sha-spec-1',
        pointCount: 401,
        pathLengthMm: 2,
      },
      config: {
        configId: 'wine-colour-intensity/v1',
        formulaRevision: 'wine-colour-intensity/v1',
        numericPolicy: 'finite-binary64/as-written/v1',
        referencePathLengthMm: 10,
        steps: [],
      },
      result: {
        value: 7.7,
        unit: 'Abs',
        readings: [{ wavelengthNm: 420, absorbance: 0.2, normalizedAbsorbance: 1 }],
        scalarValues: { 'value.A420': 0.2 },
      },
      resultManifest: { artifactId: 'art-calc-1', formatId: 'json', contentSha256: 'sha-calc-1', byteLength: 128 },
      provenance: { calculationId: 'calc-1', attemptId: 'att-1', numericPolicy: 'finite-binary64/as-written/v1', steps: [] },
    }],
    confirmations: [],
  };
  const runsPath = '/api/workflows/chianti/runs';
  let hasSample = false;
  let run: typeof started | null = null;
  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/workflows/chianti/revisions') return Response.json([latest, revision]);
    if (path === '/api/samples') {
      if (request.method === 'POST') {
        expect(await request.json()).toEqual({ name: sample.name });
        hasSample = true;
        return Response.json(sample, { status: 201 });
      }
      return Response.json(hasSample ? [sample] : []);
    }
    if (path === runsPath) {
      if (request.method === 'POST') {
        expect(await request.json()).toEqual({ sampleId: sample.sampleId, revisionId: revision.revisionId });
        run = waitingRun;
        return Response.json(run, { status: 201 });
      }
      return Response.json([
        ...(run ? [{ ...run, revisionNumber: run.revision.revisionNumber }] : []),
        { ...completedRun, revisionNumber: completedRun.revision.revisionNumber },
      ]);
    }
    if (path === runsPath + '/scan-target') return Response.json({ target: null });
    if (path === runsPath + '/' + started.runId) return Response.json(run);
    if (path === runsPath + '/' + completedRunId) return Response.json(completedRun);
    if (path === runsPath + '/' + completedRunId + '/results') return Response.json(completedResults);
    if (path === runsPath + '/' + started.runId + '/waits/' + started.preparation.waitId + '/confirm') {
      const body = await request.json();
      confirmations.push(body);
      expect(body).toEqual({
        responseKey: expect.any(String), operatorName: '李明',
        ...(dynamicFields && { sampleInput: { rowId: sampleRow.rowId, fields: submittedFields } }),
      });
      if (dynamicFields && confirmations.length === 1) {
        return Response.json({ code: 'Unavailable', message: '暂时无法确认。' }, { status: 503 });
      }
      const receipt = {
        responseKey: body.responseKey, operatorName: body.operatorName,
        runId: started.runId, waitId: started.preparation.waitId,
        nextNodeId: 'scan', confirmedAtUtc: '2026-12-04T00:35:00Z',
        ...(dynamicFields && {
          sampleInput: { rowId: sampleRow.rowId, inputRevisionId: '2a5c43eb-0a73-4949-b2d0-2151f032e15a', fields: submittedFields },
        }),
      };
      run = {
        ...started,
        status: 'PendingScan',
        currentStep: scanStep,
        preparation: { ...started.preparation, ...{ receipt } },
        ...(dynamicFields && { waits: [{ ...wait, receipt }] }),
      } as typeof started;
      return Response.json(receipt);
    }
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);
  const open = async () => {
    const workbench = render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Runs' }));
    return workbench;
  };
  const panel = () => within(screen.getByRole('tabpanel', { name: /^(Workflow Runs|Run · Chianti 1|Run · Chianti Completed)$/ }));

  try {
    const workbench = await open();
    await user.type(await panel().findByLabelText('New sample name', undefined, { timeout: 5_000 }), sample.name);
    await user.click(panel().getByRole('button', { name: 'Add sample' }));
    expect(await panel().findByRole('option', { name: /Chianti 1/ })).toBeInTheDocument();
    await panel().findByRole('option', { name: /^V1/ });
    await user.selectOptions(panel().getByLabelText('Published revision'), revision.revisionId);
    await user.click(panel().getByRole('button', { name: 'Start run' }));
    expect(await screen.findByText(started.preparation.instruction, undefined, { timeout: 5_000 })).toBeInTheDocument();
    expect(panel().getByText(started.runId)).toBeInTheDocument();
    workbench.unmount();

    await open();
    await user.click(await panel().findByRole('button', { name: 'Open run Chianti 1' }));
    expect(await screen.findByText(started.preparation.instruction, undefined, { timeout: 5_000 })).toBeInTheDocument();
    expect(panel().getByText(started.runId)).toBeInTheDocument();
    await user.type(panel().getByLabelText('Operator name'), '李明');
    const confirmPreparation = panel().getByRole('button', { name: 'Confirm preparation' });
    await waitFor(() => expect(confirmPreparation).toBeEnabled());
    if (dynamicFields) {
      const pathLength = panel().getByLabelText(/PathLength \(mm\)/);
      const factor = panel().getByLabelText(/^Factor/);
      await user.type(factor, '0');
      await user.click(confirmPreparation);
      expect(pathLength).toHaveFocus();
      expect(pathLength).toHaveAccessibleDescription('This field is required.');
      expect(factor).toHaveAccessibleDescription('Enter a finite positive number.');
      expect(confirmations).toHaveLength(0);
      await user.type(pathLength, '1.25');
      await user.clear(factor);
      await user.type(factor, '2');
      await user.click(confirmPreparation);
      expect(await panel().findByText('暂时无法确认。')).toBeInTheDocument();
      await waitFor(() => expect(confirmPreparation).toBeEnabled());
      expect(pathLength).toHaveValue('1.25');
      expect(factor).toHaveValue('2');
    }
    await user.click(confirmPreparation);
    expect(await panel().findByText('Waiting to confirm scan target')).toBeInTheDocument();
    expect(panel().getByText(/Chianti 可见光方法 · V1/)).toBeInTheDocument();
    expect(panel().queryByRole('button', { name: '启动扫描' })).not.toBeInTheDocument();
    expect(panel().getByText(started.runId)).toBeInTheDocument();
    if (dynamicFields) {
      expect(confirmations).toHaveLength(2);
      expect(confirmations[0]).toEqual(confirmations[1]);
      expect(panel().getByText('1.25 mm')).toBeInTheDocument();
      expect(panel().getByText('2', { selector: 'dd' })).toBeInTheDocument();
      expect(panel().queryByRole('textbox', { name: /PathLength/ })).not.toBeInTheDocument();
    }

    // Open completed run from 结果历史 tab and verify /results traceability
    await user.click(screen.getByRole('tab', { name: 'Workflow Runs' }));
    await user.click(await panel().findByRole('tab', { name: 'Result history' }));
    await user.click(await panel().findByRole('button', { name: 'Open result Chianti Completed' }));
    expect(await panel().findByText(/Result registration completed/)).toBeInTheDocument();
    expect(panel().getByText('7.7 Abs')).toBeInTheDocument();
    expect(panel().getByText('wine-colour-intensity/v1 (wine-colour-intensity/v1)')).toBeInTheDocument();
    expect(panel().getByText('sha-calc-1')).toBeInTheDocument();
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);

it('configures dual processing nodes sharing the scan spectrum, inserts into the control path, binds both results, and publishes', async () => {
  const user = userEvent.setup();
  const methodRev1 = '11111111-1111-1111-1111-111111111101';
  const methodRevisions = [
    {
      revisionId: methodRev1,
      methodId: '22222222-2222-2222-2222-222222222201',
      methodCode: 'CHIANTI-VIS',
      methodName: 'Chianti 可见光方法',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 1,
      parameters: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1,
        uvLampEnabled: false,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 340,
      },
      effectiveLampSwitchWavelengthNm: null,
      expectedPointCount: 401,
      scanSpeedNmPerMin: 960,
      resultUnit: 'A',
      publishedAtUtc: '2026-12-04T00:00:00Z',
      methodType: 'Scan',
    },
  ];
  const initialDef = structuredClone(chiantiDefinition);
  const scanNode = initialDef.nodes.find((n) => n.typeId === 'measurement.scan');
  if (scanNode && scanNode.typeId === 'measurement.scan') scanNode.config.methodRevisionId = methodRev1;
  const colourNode = initialDef.nodes.find(node => node.id === 'colour');
  if (colourNode?.typeId === 'processing.scientific') colourNode.config = {
    spectrumName: 'Spectrum', numericVariables: [],
    steps: [{ name: 'Colour', expression: 'YVal(420)', unit: 'Abs', registerResult: true }],
  };

  let draft: WorkflowDraftResponse = {
    version: 1,
    definition: initialDef,
    positions: { prepare: { x: 0, y: 0 }, scan: { x: 236, y: 0 }, colour: { x: 236, y: 140 }, register: { x: 472, y: 140 } },
    latestRevision: null,
  };
  let lastSavedDef: WorkflowContent['definition'] | null = null;
  const revisionId = '7fafb71f-8b04-4c76-83d7-eeefaf0137a7';

  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/methods/revisions') return Response.json(methodRevisions);
    if (path === '/api/workflows/chianti/draft' && request.method === 'GET') return Response.json(draft);
    if (path === '/api/workflows/chianti/draft' && request.method === 'PUT') {
      const { expectedVersion, ...content } = await request.json() as WorkflowContent & { expectedVersion: number };
      expect(expectedVersion).toBe(draft.version);
      lastSavedDef = content.definition;
      draft = { ...draft, ...content, version: draft.version + 1 };
      return Response.json(draft);
    }
    if (path === '/api/workflows/chianti/validate') {
      return Response.json({ issues: [] });
    }
    if (path === '/api/workflows/chianti/revisions') {
      const revision = {
        revisionId, definitionId: draft.definition.definitionId, revisionNumber: 1,
        draftVersion: draft.version, publishedAtUtc: '2026-12-04T00:00:00Z',
      };
      draft = { ...draft, latestRevision: revision };
      return Response.json(revision, { status: 201 });
    }
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);

  try {
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Designer' }));
    await screen.findByRole('button', { name: 'Add Scientific calculation' }, { timeout: 5_000 });

    await user.click(screen.getByRole('button', { name: 'Add Scientific calculation' }));
    const titleInput = await screen.findByLabelText('Node name');
    await user.clear(titleInput);
    await user.type(titleInput, '色调计算');

    await user.click(screen.getByRole('button', { name: 'Edit processing steps…' }));
    const editor = screen.getByRole('dialog');
    await user.click(within(editor).getByRole('button', { name: 'New step' }));
    fireEvent.change(within(editor).getByRole('combobox', { name: 'Expression' }), { target: { value: 'YVal(520)' } });
    await user.click(within(editor).getByRole('checkbox', { name: 'Register as result' }));
    await user.click(within(editor).getByRole('button', { name: 'Apply to draft' }));

    await user.click(screen.getByRole('combobox', { name: 'Input · Saved raw spectrum' }));
    await user.click(await screen.findByRole('option', { name: 'Visible scan' }));

    await user.click(screen.getByRole('combobox', { name: 'Insert after node' }));
    await user.click(await screen.findByRole('option', { name: 'Colour intensity calculation' }));
    expect(screen.getByLabelText('Control predecessor')).toHaveValue('Colour intensity calculation');

    // Verify disconnecting and manually reconnecting via NodeInspector control-edge actions
    await user.click(screen.getByRole('button', { name: 'Disconnect predecessor' }));
    expect(screen.getByLabelText('Control predecessor')).toHaveValue('None (start or unconnected)');
    await user.click(screen.getByRole('button', { name: 'Disconnect successor' }));
    await user.click(screen.getByRole('combobox', { name: 'Control successor' }));
    await user.click(await screen.findByRole('option', { name: 'Result registration' }));
    fireEvent.click(within(screen.getByRole('region', { name: 'Workflow canvas' })).getByText('Colour intensity calculation'));
    await user.click(screen.getByRole('combobox', { name: 'Control successor' }));
    await user.click(await screen.findByRole('option', { name: '色调计算' }));

    // Select 结果登记 on canvas and bind both colour and hue
    fireEvent.click(within(screen.getByRole('region', { name: 'Workflow canvas' })).getByText('result.register'));
    const colourCheckbox = await screen.findByRole('checkbox', { name: 'Colour intensity calculation' });
    const hueCheckbox = screen.getByRole('checkbox', { name: '色调计算' });
    expect(colourCheckbox).toBeChecked();
    expect(hueCheckbox).not.toBeChecked();
    await user.click(hueCheckbox);
    expect(hueCheckbox).toBeChecked();
    expect(screen.getByText('Input · Formal calculation result (2 bound)')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft version 2')).toBeInTheDocument();
    expect(lastSavedDef).not.toBeNull();
    expect(lastSavedDef!.nodes).toHaveLength(5);
    expect(lastSavedDef!.edges).toHaveLength(4);
    expect(lastSavedDef!.bindings).toHaveLength(4);
    expect(lastSavedDef!.bindings.filter((b) => b.from.nodeId === 'scan' && b.from.portId === 'spectrum')).toHaveLength(2);
    expect(lastSavedDef!.bindings.filter((b) => b.to.nodeId === 'register' && b.to.portId === 'results')).toHaveLength(2);

    await user.click(screen.getByRole('button', { name: 'Validate definition' }));
    expect(await screen.findByText('Definition is valid.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Publish revision' }));
    expect(await screen.findByText('Published V1')).toHaveAttribute('title', revisionId);
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);

it('renders dual registered results sharing one raw spectrum and preserves completed calculation evidence on second calculation failure', async () => {
  const user = userEvent.setup();
  const sample = { sampleId: 'e6f8f642-dd2d-4d71-a565-111111111111', name: 'Chianti Dual' };
  const partialSample = { sampleId: 'e6f8f642-dd2d-4d71-a565-999999999999', name: 'Chianti Partial' };
  const revision = {
    revisionId: 'e6f8f642-dd2d-4d71-a565-222222222222', definitionId: 'chianti-colour-analysis',
    revisionNumber: 2, draftVersion: 2, publishedAtUtc: '2026-12-04T00:00:00Z',
  };
  const dualRunId = 'e6f8f642-dd2d-4d71-a565-777777777778';
  const partialRunId = 'e6f8f642-dd2d-4d71-a565-777777777779';

  const dualRun = {
    runId: dualRunId, sample, revision, workflowTitle: 'Chianti 色强与色调分析',
    status: 'Completed', startedAtUtc: '2026-12-04T00:10:00Z',
    currentStep: { id: 'register', title: '结果登记', typeId: 'result.register', typeVersion: '1.0.0' },
    preparation: null,
  };
  const dualResults = {
    runId: dualRunId,
    sample,
    revision,
    workflowTitle: 'Chianti 色强与色调分析',
    registrationNodeId: 'register',
    registeredAtUtc: '2026-12-04T00:15:00Z',
    acquisitions: [{
      scanNodeId: 'scan',
      scanNodeTitle: '可见光扫描',
      acquisitionId: 'acq-dual-1',
      requestId: 'req-dual-1',
      operationId: 'op-dual-1',
      instrumentId: 'inst-phoenix-1',
      artifactId: 'art-spec-shared',
      receivedPointCount: 401,
      expectedPointCount: 401,
      methodSnapshot: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        expectedPointCount: 401,
        actionType: 'PassiveScan',
        actionVersion: 1,
        semanticDigest: 'digest-dual',
        methodCode: 'CHIANTI-VIS',
        methodName: 'Chianti 可见光方法',
        methodRevisionId: '11111111-1111-1111-1111-111111111101',
        methodRevisionNumber: 1,
        measurementMode: 'Absorbance',
        resultUnit: 'A',
        slitBandwidthNm: 1,
      },
    }],
    results: [
      {
        calculationNodeId: 'colour',
        calculationNodeTitle: '色强计算',
        calculationId: 'calc-colour-1',
        input: {
          artifactId: 'art-spec-shared',
          acquisitionId: 'acq-dual-1',
          operationId: 'op-dual-1',
          contentSha256: 'sha-spec-shared',
          pointCount: 401,
          pathLengthMm: 2,
        },
        config: {
          configId: 'wine-colour-intensity/v1',
          formulaRevision: 'wine-colour-intensity/v1',
          numericPolicy: 'finite-binary64/as-written/v1',
          referencePathLengthMm: 10,
          steps: [],
        },
        result: {
          value: 7.7,
          unit: 'Abs',
          readings: [{ wavelengthNm: 420, absorbance: 0.657, normalizedAbsorbance: 3.285 }],
          scalarValues: { 'value.A420': 0.657 },
        },
        resultManifest: { artifactId: 'art-calc-colour', formatId: 'json', contentSha256: 'sha-calc-colour', byteLength: 128 },
        provenance: { calculationId: 'calc-colour-1', attemptId: 'att-colour-1', numericPolicy: 'finite-binary64/as-written/v1', steps: [] },
      },
      {
        calculationNodeId: 'hue',
        calculationNodeTitle: '色调计算',
        calculationId: 'calc-hue-2',
        input: {
          artifactId: 'art-spec-shared',
          acquisitionId: 'acq-dual-1',
          operationId: 'op-dual-1',
          contentSha256: 'sha-spec-shared',
          pointCount: 401,
          pathLengthMm: 2,
        },
        config: {
          configId: 'wine-hue/v1',
          formulaRevision: 'wine-hue/v1',
          numericPolicy: 'finite-binary64/as-written/v1',
          referencePathLengthMm: 10,
          steps: [],
        },
        result: {
          value: 0.9,
          unit: '1',
          readings: [{ wavelengthNm: 520, absorbance: 0.73, normalizedAbsorbance: 3.65 }],
          scalarValues: { 'value.A520': 0.73 },
        },
        resultManifest: { artifactId: 'art-calc-hue', formatId: 'json', contentSha256: 'sha-calc-hue', byteLength: 128 },
        provenance: { calculationId: 'calc-hue-2', attemptId: 'att-hue-2', numericPolicy: 'finite-binary64/as-written/v1', steps: [] },
      },
    ],
    confirmations: [],
  };

  const partialRun = {
    runId: partialRunId, sample: partialSample, revision, workflowTitle: 'Chianti 色强与色调分析',
    status: 'CalculationNeedsAttention', startedAtUtc: '2026-12-04T00:20:00Z',
    currentStep: { id: 'hue', title: '色调计算', typeId: 'processing.scientific', typeVersion: '1.0.0' },
    preparation: null,
    scan: {
      idempotencyKey: 'scan-key-partial',
      target: { instrumentId: 'inst-phoenix-1', displayName: 'Chianti 仪器', serialNumber: 'SIM-1', isSimulated: true },
      parameters: {
        methodRevisionId: '11111111-1111-1111-1111-111111111101',
        methodId: '22222222-2222-2222-2222-222222222201',
        methodCode: 'CHIANTI-VIS',
        methodName: 'Chianti 可见光方法',
        methodRevisionNumber: 1,
        startNm: 780,
        endNm: 380,
        intervalNm: 1,
        speedCode: 7,
        measurementMode: 'Absorbance',
        resultUnit: 'A',
        expectedPointCount: 401,
      },
      phase: 'HandedOff',
      claimedAtUtc: '2026-12-04T00:20:05Z',
      evidence: {
        acquisitionId: 'acq-partial-1',
        requestId: 'req-partial-1',
        operationId: 'op-partial-1',
        acquisitionState: 'Completed',
        coverageState: 'Full',
        receivedPointCount: 401,
        expectedPointCount: 401,
        artifactId: 'art-spec-partial',
      },
      output: { acquisitionId: 'acq-partial-1', artifactId: 'art-spec-partial' },
      nodeId: 'scan',
    },
    result: { calculationId: 'calc-partial-hue', failureCode: 'ExpressionEvaluationFailed', reason: 'Division by zero in expression.' },
    calculations: [
      {
        nodeId: 'colour',
        nodeTitle: '色强计算',
        configId: 'wine-colour-intensity/v1',
        pathLengthMm: 2,
        sourceNodeId: 'scan',
        calculationId: 'calc-partial-colour',
        status: 'Completed',
      },
      {
        nodeId: 'hue',
        nodeTitle: '色调计算',
        configId: 'wine-hue/v1',
        pathLengthMm: 2,
        sourceNodeId: 'scan',
        calculationId: 'calc-partial-hue',
        status: 'NeedsAttention',
        failureCode: 'ExpressionEvaluationFailed',
        reason: 'Division by zero in expression.',
      },
    ],
  };

  const runsPath = '/api/workflows/chianti/runs';
  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/workflows/chianti/revisions') return Response.json([revision]);
    if (path === '/api/samples') return Response.json([sample, partialSample]);
    if (path === runsPath) {
      return Response.json([
        { ...dualRun, revisionNumber: revision.revisionNumber },
        { ...partialRun, revisionNumber: revision.revisionNumber },
      ]);
    }
    if (path === runsPath + '/scan-target') return Response.json({ target: null });
    if (path === runsPath + '/' + dualRunId) return Response.json(dualRun);
    if (path === runsPath + '/' + dualRunId + '/results') return Response.json(dualResults);
    if (path === runsPath + '/' + partialRunId) return Response.json(partialRun);
    if (path === runsPath + '/' + partialRunId + '/results') return Response.json({ code: 'WorkflowResultsNotFound' }, { status: 404 });
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);

  try {
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Runs' }));

    // 1. Verify partial failure run displays completed 1st calc + failed 2nd calc + raw .sp without registration
    await user.click(await screen.findByRole('button', { name: 'Open run Chianti Partial' }, { timeout: 5_000 }));
    const partialPanel = within(screen.getByRole('tabpanel', { name: 'Run · Chianti Partial' }));
    expect(await partialPanel.findByText('色强计算 · Completed', undefined, { timeout: 5_000 })).toBeInTheDocument();
    expect(partialPanel.getByText('calc-partial-colour')).toBeInTheDocument();
    expect(partialPanel.getByRole('link', { name: 'Download calculation artifact' }))
      .toHaveAttribute('href', '/api/scientific-calculations/calc-partial-colour/artifact');
    expect(partialPanel.getByText('色调计算 · Needs attention')).toBeInTheDocument();
    expect(partialPanel.getByText('calc-partial-hue')).toBeInTheDocument();
    expect(partialPanel.getByText(/ExpressionEvaluationFailed · Division by zero in expression\./)).toBeInTheDocument();
    expect(partialPanel.getByRole('link', { name: 'Download raw .sp' }))
      .toHaveAttribute('href', '/api/acquisitions/acq-partial-1/sp');
    expect(partialPanel.queryByText(/Result registration completed/)).not.toBeInTheDocument();

    // 2. Verify completed dual-result run displays both results and shared spectrum ArtifactId
    await user.click(screen.getByRole('tab', { name: 'Workflow Runs' }));
    const runsPanel = within(screen.getByRole('tabpanel', { name: 'Workflow Runs' }));
    await user.click(await runsPanel.findByRole('tab', { name: 'Result history' }));
    await user.click(await runsPanel.findByRole('button', { name: 'Open result Chianti Dual' }));
    const dualPanel = within(screen.getByRole('tabpanel', { name: 'Run · Chianti Dual' }));
    expect(await dualPanel.findByText(/Result registration completed \(2 formal result\(s\)/)).toBeInTheDocument();
    expect(dualPanel.getByText('7.7 Abs')).toBeInTheDocument();
    expect(dualPanel.getByText('0.9')).toBeInTheDocument();
    expect(dualPanel.getByText('calc-colour-1')).toBeInTheDocument();
    expect(dualPanel.getByText('calc-hue-2')).toBeInTheDocument();
    expect(dualPanel.getByText('wine-colour-intensity/v1 (wine-colour-intensity/v1)')).toBeInTheDocument();
    expect(dualPanel.getByText('wine-hue/v1 (wine-hue/v1)')).toBeInTheDocument();
    expect(dualPanel.getAllByText('art-spec-shared')).toHaveLength(3);
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);

it('configures manual.confirm review stage with independent instruction between hue and register and publishes V2', async () => {
  const user = userEvent.setup();
  const methodRev1 = '11111111-1111-1111-1111-111111111101';
  const methodRevisions = [
    {
      revisionId: methodRev1,
      methodId: '22222222-2222-2222-2222-222222222201',
      methodCode: 'CHIANTI-VIS',
      methodName: 'Chianti 可见光方法',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 1,
      parameters: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1,
        uvLampEnabled: false,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 340,
      },
      effectiveLampSwitchWavelengthNm: null,
      expectedPointCount: 401,
      scanSpeedNmPerMin: 960,
      resultUnit: 'A',
      publishedAtUtc: '2026-12-04T00:00:00Z',
      methodType: 'Scan',
    },
  ];
  const processingConfigs = [
    { configId: 'wine-colour-intensity/v1', displayName: '红酒色强 (v1)', formulaRevision: 'wine-colour-intensity/v1', outputUnit: 'Abs', referencePathLengthMm: 10 },
    { configId: 'wine-hue/v1', displayName: '红酒色调 (v1)', formulaRevision: 'wine-hue/v1', outputUnit: '1', referencePathLengthMm: 10 },
  ];
  const dualDef: WorkflowContent['definition'] = {
    schemaVersion: 1,
    definitionId: 'chianti-colour-analysis',
    title: 'Chianti 色强与色调分析',
    nodes: [
      { id: 'prepare', title: '制样确认', typeId: 'manual.confirm', typeVersion: '1.0.0', config: { instruction: '完成制样并确认样品已就绪。', role: 'preparation' } },
      { id: 'scan', title: '可见光扫描', typeId: 'measurement.scan', typeVersion: '1.0.0', config: { methodRevisionId: methodRev1 } },
      { id: 'colour', title: '色强计算', typeId: 'processing.scientific', typeVersion: '1.0.0', config: { configId: 'wine-colour-intensity/v1', pathlengthMm: 2 } },
      { id: 'hue', title: '色调计算', typeId: 'processing.scientific', typeVersion: '1.0.0', config: { configId: 'wine-hue/v1', pathlengthMm: 2 } },
      { id: 'register', title: '结果登记', typeId: 'result.register', typeVersion: '1.0.0', config: {} },
    ],
    edges: [
      { id: 'e1', source: 'prepare', target: 'scan' },
      { id: 'e2', source: 'scan', target: 'colour' },
      { id: 'e3', source: 'colour', target: 'hue' },
      { id: 'e4', source: 'hue', target: 'register' },
    ],
    bindings: [
      { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } },
      { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'hue', portId: 'spectrum' } },
      { from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
      { from: { nodeId: 'hue', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
    ],
  };

  let draft: WorkflowDraftResponse = {
    version: 1,
    definition: dualDef,
    positions: {
      prepare: { x: 0, y: 0 }, scan: { x: 236, y: 0 }, colour: { x: 236, y: 140 }, hue: { x: 236, y: 280 }, register: { x: 472, y: 280 },
    },
    latestRevision: null,
  };
  let lastSavedDef: WorkflowContent['definition'] | null = null;
  const revisionId = '99999999-9999-9999-9999-999999999902';

  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/methods/revisions') return Response.json(methodRevisions);
    if (path === '/api/scientific-calculations/configs') return Response.json(processingConfigs);
    if (path === '/api/workflows/chianti/draft' && request.method === 'GET') return Response.json(draft);
    if (path === '/api/workflows/chianti/draft' && request.method === 'PUT') {
      const { expectedVersion, ...content } = await request.json() as WorkflowContent & { expectedVersion: number };
      expect(expectedVersion).toBe(draft.version);
      lastSavedDef = content.definition;
      draft = { ...draft, ...content, version: draft.version + 1 };
      return Response.json(draft);
    }
    if (path === '/api/workflows/chianti/validate') return Response.json({ issues: [] });
    if (path === '/api/workflows/chianti/revisions') {
      const revision = {
        revisionId, definitionId: draft.definition.definitionId, revisionNumber: 2,
        draftVersion: draft.version, publishedAtUtc: '2026-12-04T00:00:00Z',
      };
      draft = { ...draft, latestRevision: revision };
      return Response.json(revision, { status: 201 });
    }
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);

  try {
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Designer' }));
    await screen.findByRole('button', { name: 'Add Manual confirmation' }, { timeout: 5_000 });

    await user.click(screen.getByRole('button', { name: 'Add Manual confirmation' }));
    const titleInput = await screen.findByLabelText('Node name');
    await user.clear(titleInput);
    await user.type(titleInput, '复核门禁');

    await user.click(screen.getByRole('combobox', { name: 'Confirmation stage' }));
    await user.click(await screen.findByRole('option', { name: /Result review/ }));

    const instructionInput = screen.getByLabelText('Instructions');
    await user.clear(instructionInput);
    await user.type(instructionInput, '复核色强与色调结果，确认后再登记。');

    expect(screen.getByText('Result review · Awaiting operator confirmation')).toBeInTheDocument();

    await user.click(screen.getByRole('combobox', { name: 'Insert after node' }));
    await user.click(await screen.findByRole('option', { name: '色调计算' }));
    expect(screen.getByLabelText('Control predecessor')).toHaveValue('色调计算');

    // StepCards distinguish preparation vs review roles explicitly
    const canvas = within(screen.getByRole('region', { name: 'Workflow canvas' }));
    expect(canvas.getByText('制样确认')).toBeInTheDocument();
    expect(canvas.getByText('Preparation confirmation')).toBeInTheDocument();
    expect(canvas.getByText('Result review')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft version 2')).toBeInTheDocument();
    expect(lastSavedDef).not.toBeNull();
    expect(lastSavedDef!.nodes).toHaveLength(6);
    const manualNodes = lastSavedDef!.nodes.filter((n) => n.typeId === 'manual.confirm');
    expect(manualNodes).toHaveLength(2);
    expect(manualNodes[0].config).toEqual({ instruction: '完成制样并确认样品已就绪。', role: 'preparation' });
    expect(manualNodes[1].config).toEqual({ instruction: '复核色强与色调结果，确认后再登记。', role: 'review' });
    const reviewNodeId = manualNodes[1].id;
    expect(lastSavedDef!.edges.some((e) => e.source === 'hue' && e.target === reviewNodeId)).toBe(true);
    expect(lastSavedDef!.edges.some((e) => e.source === reviewNodeId && e.target === 'register')).toBe(true);

    await user.click(screen.getByRole('button', { name: 'Validate definition' }));
    expect(await screen.findByText('Definition is valid.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Publish revision' }));
    expect(await screen.findByText('Published V2')).toHaveAttribute('title', revisionId);
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);

it('transitions to WaitingForReview via polling, confirms review without instrument target, and renders both confirmations in traceability view', async () => {
  const user = userEvent.setup();
  const sample = { sampleId: 'e6f8f642-dd2d-4d71-a565-111111111112', name: 'Chianti V2 Review' };
  const revision = {
    revisionId: 'e6f8f642-dd2d-4d71-a565-222222222223', definitionId: 'chianti-colour-analysis',
    revisionNumber: 2, draftVersion: 2, publishedAtUtc: '2026-12-04T00:00:00Z',
  };
  const runId = 'e6f8f642-dd2d-4d71-a565-888888888888';
  const prepWaitId = 'e6f8f642-dd2d-4d71-a565-888888888881';
  const reviewWaitId = 'e6f8f642-dd2d-4d71-a565-888888888882';
  const prepWaitCompleted = {
    waitId: prepWaitId,
    nodeId: 'prepare',
    nodeTitle: '制样确认',
    role: 'preparation',
    instruction: '完成制样并确认样品已就绪。',
    receipt: {
      runId,
      waitId: prepWaitId,
      responseKey: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1',
      operatorName: 'Operator Chen',
      confirmedAtUtc: '2026-12-04T00:31:00Z',
      nextNodeId: 'scan',
    },
  };
  const reviewWaitPending = {
    waitId: reviewWaitId,
    nodeId: 'review',
    nodeTitle: '结果复核',
    role: 'review',
    instruction: '复核色强与色调结果，确认后再登记。',
    receipt: null,
  };
  const baseScan = {
    idempotencyKey: 'scan-key-v2',
    target: { instrumentId: 'inst-phoenix-1', displayName: 'Chianti 仪器', serialNumber: 'SIM-1', isSimulated: true },
    parameters: {
      methodRevisionId: '11111111-1111-1111-1111-111111111101',
      methodId: '22222222-2222-2222-2222-222222222201',
      methodCode: 'CHIANTI-VIS',
      methodName: 'Chianti 可见光方法',
      methodRevisionNumber: 1,
      startNm: 780,
      endNm: 380,
      intervalNm: 1,
      speedCode: 7,
      measurementMode: 'Absorbance',
      resultUnit: 'A',
      expectedPointCount: 401,
    },
    phase: 'HandedOff',
    claimedAtUtc: '2026-12-04T00:31:05Z',
    evidence: {
      acquisitionId: 'acq-v2-1',
      requestId: 'req-v2-1',
      operationId: 'op-v2-1',
      acquisitionState: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 401,
      expectedPointCount: 401,
      artifactId: 'art-spec-shared',
    },
    output: { acquisitionId: 'acq-v2-1', artifactId: 'art-spec-shared' },
    nodeId: 'scan',
  };
  const completedCalcs = [
    {
      nodeId: 'colour',
      nodeTitle: '色强计算',
      configId: 'wine-colour-intensity/v1',
      pathLengthMm: 2,
      sourceNodeId: 'scan',
      calculationId: 'calc-v2-colour',
      status: 'Completed',
    },
    {
      nodeId: 'hue',
      nodeTitle: '色调计算',
      configId: 'wine-hue/v1',
      pathLengthMm: 2,
      sourceNodeId: 'scan',
      calculationId: 'calc-v2-hue',
      status: 'Completed',
    },
  ];
  const pendingCalcRun = {
    runId, sample, revision, workflowTitle: 'Chianti 色强与色调分析（复核后登记）',
    status: 'PendingCalculation', startedAtUtc: '2026-12-04T00:30:00Z',
    currentStep: { id: 'hue', title: '色调计算', typeId: 'processing.scientific', typeVersion: '1.0.0' },
    preparation: { waitId: prepWaitId, instruction: prepWaitCompleted.instruction, receipt: prepWaitCompleted.receipt },
    currentWait: null,
    waits: [prepWaitCompleted],
    scan: baseScan,
    calculations: [completedCalcs[0]],
  };
  const waitingReviewRun = {
    ...pendingCalcRun,
    status: 'WaitingForReview',
    currentStep: {
      id: 'review',
      title: '结果复核',
      typeId: 'manual.confirm',
      typeVersion: '1.0.0',
      manualConfirmation: { instruction: reviewWaitPending.instruction, role: 'review' },
    },
    currentWait: reviewWaitPending,
    waits: [prepWaitCompleted, reviewWaitPending],
    calculations: completedCalcs,
  };
  let runGetCount = 0;
  let reviewConfirmed = false;
  let resultsGetCount = 0;
  let scanTargetCalls = 0;

  const v2Results = {
    runId,
    sample,
    revision,
    workflowTitle: 'Chianti 色强与色调分析（复核后登记）',
    registrationNodeId: 'register',
    registeredAtUtc: '2026-12-04T00:36:00Z',
    acquisitions: [{
      scanNodeId: 'scan',
      scanNodeTitle: '可见光扫描',
      acquisitionId: 'acq-v2-1',
      requestId: 'req-v2-1',
      operationId: 'op-v2-1',
      instrumentId: 'inst-phoenix-1',
      artifactId: 'art-spec-shared',
      receivedPointCount: 401,
      expectedPointCount: 401,
      methodSnapshot: {
        startWavelengthNm: 780,
        endWavelengthNm: 380,
        intervalNm: 1,
        scanSpeedCode: 7,
        expectedPointCount: 401,
        actionType: 'PassiveScan',
        actionVersion: 1,
        semanticDigest: 'digest-v2',
        methodCode: 'CHIANTI-VIS',
        methodName: 'Chianti 可见光方法',
        methodRevisionId: '11111111-1111-1111-1111-111111111101',
        methodRevisionNumber: 1,
        measurementMode: 'Absorbance',
        resultUnit: 'A',
        slitBandwidthNm: 1,
      },
    }],
    results: [
      {
        calculationNodeId: 'colour',
        calculationNodeTitle: '色强计算',
        calculationId: 'calc-v2-colour',
        input: {
          artifactId: 'art-spec-shared',
          acquisitionId: 'acq-v2-1',
          operationId: 'op-v2-1',
          contentSha256: 'sha-spec-shared',
          pointCount: 401,
          pathLengthMm: 2,
        },
        config: {
          configId: 'wine-colour-intensity/v1',
          formulaRevision: 'wine-colour-intensity/v1',
          numericPolicy: 'finite-binary64/as-written/v1',
          referencePathLengthMm: 10,
          steps: [],
        },
        result: {
          value: 7.7,
          unit: 'Abs',
          readings: [{ wavelengthNm: 420, absorbance: 0.657, normalizedAbsorbance: 3.285 }],
          scalarValues: { 'value.A420': 0.657 },
        },
        resultManifest: { artifactId: 'art-calc-colour', formatId: 'json', contentSha256: 'sha-calc-colour', byteLength: 128 },
        provenance: { calculationId: 'calc-v2-colour', attemptId: 'att-colour-1', numericPolicy: 'finite-binary64/as-written/v1', steps: [] },
      },
      {
        calculationNodeId: 'hue',
        calculationNodeTitle: '色调计算',
        calculationId: 'calc-v2-hue',
        input: {
          artifactId: 'art-spec-shared',
          acquisitionId: 'acq-v2-1',
          operationId: 'op-v2-1',
          contentSha256: 'sha-spec-shared',
          pointCount: 401,
          pathLengthMm: 2,
        },
        config: {
          configId: 'wine-hue/v1',
          formulaRevision: 'wine-hue/v1',
          numericPolicy: 'finite-binary64/as-written/v1',
          referencePathLengthMm: 10,
          steps: [],
        },
        result: {
          value: 0.9,
          unit: null,
          readings: [{ wavelengthNm: 520, absorbance: 0.73, normalizedAbsorbance: 3.65 }],
          scalarValues: { 'value.A520': 0.73 },
        },
        resultManifest: { artifactId: 'art-calc-hue', formatId: 'json', contentSha256: 'sha-calc-hue', byteLength: 128 },
        provenance: { calculationId: 'calc-v2-hue', attemptId: 'att-hue-2', numericPolicy: 'finite-binary64/as-written/v1', steps: [] },
      },
    ],
    confirmations: [
      {
        nodeId: 'prepare',
        nodeTitle: '制样确认',
        role: 'preparation',
        instruction: prepWaitCompleted.instruction,
        waitId: prepWaitId,
        responseKey: prepWaitCompleted.receipt.responseKey,
        operatorName: 'Operator Chen',
        confirmedAtUtc: prepWaitCompleted.receipt.confirmedAtUtc,
        nextNodeId: 'scan',
      },
      {
        nodeId: 'review',
        nodeTitle: '结果复核',
        role: 'review',
        instruction: reviewWaitPending.instruction,
        waitId: reviewWaitId,
        responseKey: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb2',
        operatorName: 'Reviewer Wang',
        confirmedAtUtc: '2026-12-04T00:35:00Z',
        nextNodeId: 'register',
      },
    ],
  };

  const runsPath = '/api/workflows/chianti/runs';
  const fetchImpl = vi.fn<typeof fetch>(async (input) => {
    const request = input as Request;
    const path = new URL(request.url).pathname;
    if (path === '/api/instruments') return Response.json([]);
    if (path === '/api/system/status') return Response.json(makeOpenStatus());
    if (path === '/api/workflows/chianti/revisions') return Response.json([revision]);
    if (path === '/api/samples') return Response.json([sample]);
    if (path === runsPath) {
      return Response.json([{ ...pendingCalcRun, revisionNumber: revision.revisionNumber }]);
    }
    if (path === runsPath + '/scan-target') {
      scanTargetCalls += 1;
      return Response.json({ target: null });
    }
    if (path === runsPath + '/' + runId) {
      runGetCount += 1;
      if (reviewConfirmed) {
        return Response.json({
          ...waitingReviewRun,
          status: 'Completed',
          currentStep: { id: 'register', title: '结果登记', typeId: 'result.register', typeVersion: '1.0.0' },
          currentWait: null,
          waits: [
            prepWaitCompleted,
            {
              ...reviewWaitPending,
              receipt: {
                runId,
                waitId: reviewWaitId,
                responseKey: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb2',
                operatorName: 'Reviewer Wang',
                confirmedAtUtc: '2026-12-04T00:35:00Z',
                nextNodeId: 'register',
              },
            },
          ],
        });
      }
      return Response.json(runGetCount === 1 ? pendingCalcRun : waitingReviewRun);
    }
    if (path === runsPath + '/' + runId + '/waits/' + reviewWaitId + '/confirm') {
      const body = await request.json() as { responseKey: string; operatorName: string; instrumentId?: string };
      expect(body.operatorName).toBe('Reviewer Wang');
      expect(body.instrumentId).toBeUndefined();
      reviewConfirmed = true;
      return Response.json({
        runId,
        waitId: reviewWaitId,
        responseKey: body.responseKey,
        operatorName: body.operatorName,
        confirmedAtUtc: '2026-12-04T00:35:00Z',
        nextNodeId: 'register',
      });
    }
    if (path === runsPath + '/' + runId + '/results') {
      resultsGetCount += 1;
      return Response.json(v2Results);
    }
    return Response.json({ code: 'NotFound' }, { status: 404 });
  });
  vi.stubGlobal('fetch', fetchImpl);

  try {
    render(<Workbench apiClient={createHttpApiClient(fetchImpl)} realtimeClient={new FakeRealtimeClient()} />);
    await user.click(screen.getByRole('button', { name: 'Open Workflow Runs' }));
    await user.click(await screen.findByRole('button', { name: 'Open run Chianti V2 Review' }, { timeout: 5_000 }));
    const panel = within(screen.getByRole('tabpanel', { name: 'Run · Chianti V2 Review' }));

    // Initially PendingCalculation, then automatically transitions to WaitingForReview via refetchInterval
    const reviewCard = within(await panel.findByRole('region', { name: /Result review/ }, { timeout: 4_000 }));
    expect(resultsGetCount).toBe(0);
    expect(scanTargetCalls).toBe(0);

    // Independent cards for preparation receipt and review todo
    const prepCard = within(panel.getByRole('region', { name: /制样确认/ }));
    expect(prepCard.getByText('完成制样并确认样品已就绪。')).toBeInTheDocument();
    expect(prepCard.getByText(/Operator Chen/)).toBeInTheDocument();

    expect(reviewCard.getByText('Waiting for manual review')).toBeInTheDocument();
    expect(reviewCard.getByText('复核色强与色调结果，确认后再登记。')).toBeInTheDocument();
    expect(reviewCard.queryByText(/扫描目标/)).not.toBeInTheDocument();

    await user.type(reviewCard.getByLabelText('Operator name'), 'Reviewer Wang');
    await user.click(reviewCard.getByRole('button', { name: 'Confirm review & register' }));

    // Completes and displays both results + both confirmation receipts inside RegisteredResults traceability view
    expect(await panel.findByText(/Result registration completed \(2 formal result\(s\)/, undefined, { timeout: 4_000 })).toBeInTheDocument();
    expect(panel.getByText('7.7 Abs')).toBeInTheDocument();
    expect(panel.getByText('0.9')).toBeInTheDocument();
    const traceSection = within(panel.getByRole('region', { name: 'Confirmation & review trace' }));
    expect(traceSection.getByText(/Operator Chen/)).toBeInTheDocument();
    expect(traceSection.getByText(/Reviewer Wang/)).toBeInTheDocument();
    expect(traceSection.getByText('完成制样并确认样品已就绪。')).toBeInTheDocument();
    expect(traceSection.getByText('复核色强与色调结果，确认后再登记。')).toBeInTheDocument();
  } finally {
    vi.unstubAllGlobals();
  }
}, 15_000);
