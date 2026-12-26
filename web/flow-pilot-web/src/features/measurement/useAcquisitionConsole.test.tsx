import { act, renderHook, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { createWorkbenchQueryClient } from '../../infrastructure/query/queryClient';
import type { RegisteredInstrument } from '../instruments/instrumentApi';
import { createHttpApiClient, type FlowPilotApiClient } from './acquisitionApi';
import type {
  AcquisitionRealtimeClient,
  AcquisitionUpdatedHubEvent,
  SpectrumChunkStagedHubEvent,
  SystemStatusChangedHubEvent,
} from './acquisitionRealtime';
import {
  isActiveAcquisitionState,
  isTerminalAcquisitionState,
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
} from './acquisitionTypes';
import type { SystemStatusResponse } from './recoveryTypes';
import { useAcquisitionConsole } from './useAcquisitionConsole';

function createFakeRealtime() {
  const acqHandlers = new Set<(event: AcquisitionUpdatedHubEvent) => void>();
  const chunkHandlers = new Set<(event: SpectrumChunkStagedHubEvent) => void>();
  const statusHandlers = new Set<(event: SystemStatusChangedHubEvent) => void>();
  const reconnectingHandlers = new Set<(error?: Error) => void>();
  const reconnectedHandlers = new Set<(connectionId?: string) => void>();
  const closeHandlers = new Set<(error?: Error) => void>();

  const client: AcquisitionRealtimeClient = {
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    subscribeInstrument: vi.fn(async () => undefined),
    unsubscribeInstrument: vi.fn(async () => undefined),
    subscribeAcquisition: vi.fn(async () => undefined),
    unsubscribeAcquisition: vi.fn(async () => undefined),
    onAcquisitionUpdated: (handler) => {
      acqHandlers.add(handler);
      return () => acqHandlers.delete(handler);
    },
    onSpectrumChunkStaged: (handler) => {
      chunkHandlers.add(handler);
      return () => chunkHandlers.delete(handler);
    },
    onSystemStatusChanged: (handler) => {
      statusHandlers.add(handler);
      return () => statusHandlers.delete(handler);
    },
    onReconnecting: (handler) => {
      reconnectingHandlers.add(handler);
      return () => reconnectingHandlers.delete(handler);
    },
    onReconnected: (handler) => {
      reconnectedHandlers.add(handler);
      return () => reconnectedHandlers.delete(handler);
    },
    onClose: (handler) => {
      closeHandlers.add(handler);
      return () => closeHandlers.delete(handler);
    },
  };

  return {
    client,
    emitAcquisitionUpdated: (event: AcquisitionUpdatedHubEvent) => {
      for (const handler of acqHandlers) handler(event);
    },
    emitSpectrumChunkStaged: (event: SpectrumChunkStagedHubEvent) => {
      for (const handler of chunkHandlers) handler(event);
    },
    emitSystemStatusChanged: (event: SystemStatusChangedHubEvent) => {
      for (const handler of statusHandlers) handler(event);
    },
    emitReconnected: () => {
      for (const handler of reconnectedHandlers) handler('conn-2');
    },
  };
}

function makeStatus(instrumentId = 'inst-phoenix-1'): SystemStatusResponse {
  return {
    instrumentId,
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
      runtimeVersion: 3,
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
      hardwareIdentity: {
        serialNumber: 'L35-001',
        model: 'GA',
        firmwareVersion: '1.0',
        hardwareVersion: '1.0',
      },
      canExecuteNewScan: true,
      pendingSpoolChunks: 0,
      activeOperationId: null,
      blockingReasons: [],
    },
  };
}

function makeAcquisition(overrides: Partial<AcquisitionRecord>): AcquisitionRecord {
  return {
    acquisitionId: 'acq-default',
    requestId: 'req-default',
    instrumentId: 'inst-phoenix-1',
    operationId: 'op-default',
    sampleLabel: 'Sample',
    methodSnapshot: {
      startWavelengthNm: 600,
      endWavelengthNm: 500,
      intervalNm: 2,
      scanSpeedCode: 7,
      expectedPointCount: 51,
      actionType: 'PassiveScan',
      actionVersion: 1,
      semanticDigest: 'sha256-digest',
    },
    coverageState: 'None',
    receivedPointCount: 0,
    expectedPointCount: 51,
    artifactId: null,
    state: 'Running',
    failureReason: null,
    version: 1,
    createdAtUtc: '2026-12-25T10:00:00Z',
    updatedAtUtc: '2026-12-25T10:00:00Z',
    ...overrides,
  };
}

function makeInstrument(instrumentId: string): RegisteredInstrument {
  return {
    instrumentId,
    displayName: 'Phoenix A',
    model: 'Lambda 35',
    serialNumber: 'SN-1',
    host: '127.0.0.1',
    port: 5001,
    isEnabled: true,
    hasConnectionDetails: true,
    canConnect: true,
  };
}

function createWrapper(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

describe('useAcquisitionConsole TanStack Query boundary', () => {
  it('stores server-authoritative data in TanStack Query cache under structured keys', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();
    const acq = makeAcquisition({
      acquisitionId: 'acq-1',
      state: 'Completed',
      coverageState: 'Full',
      receivedPointCount: 2,
      expectedPointCount: 2,
      artifactId: 'art-1',
      version: 4,
    });
    const spectrum: AcquisitionSpectrumResult = {
      acquisitionId: 'acq-1',
      artifactId: 'art-1',
      isPartial: false,
      pointCount: 2,
      xUnit: 'nm',
      yUnit: 'A',
      points: [
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
      ],
    };
    const artifact: ArtifactInfo = {
      artifactId: 'art-1',
      formatId: 'SP',
      contentSha256: 'abc123',
      byteLength: 128,
      isPartial: false,
      pointCount: 2,
      fileName: 'art-1.sp',
      downloadUrl: '/api/acquisitions/acq-1/sp',
      createdAtUtc: '2026-12-25T10:00:05Z',
    };
    const instrument = makeInstrument('inst-phoenix-1');

    const apiClient: FlowPilotApiClient = {
      instruments: {
        list: vi.fn(async () => [instrument]),
        select: vi.fn(),
        register: vi.fn(),
        update: vi.fn(),
        testConnection: vi.fn(),
        setDefault: vi.fn(),
        archive: vi.fn(),
      },
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [acq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => acq),
      getSpectrum: vi.fn(async () => spectrum),
      getArtifactInfo: vi.fn(async () => artifact),
      startAcquisition: vi.fn(async () => acq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'cs-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-1');
      expect(result.current.artifactInfo?.artifactId).toBe('art-1');
      expect(result.current.registeredInstruments).toEqual([instrument]);
    });

    expect(queryClient.getQueryData(['acquisitions', 'status'])).toMatchObject({
      instrumentId: 'inst-phoenix-1',
    });
    expect(queryClient.getQueryData(['acquisitions', 'list'])).toEqual({
      items: [acq],
      totalCount: 1,
    });
    expect(queryClient.getQueryData(['instruments', 'list'])).toEqual([instrument]);
    expect(queryClient.getQueryData(['acquisition', 'acq-1', 'detail'])).toEqual(acq);
    expect(queryClient.getQueryData(['acquisition', 'acq-1', 'spectrum'])).toEqual(spectrum);
    expect(queryClient.getQueryData(['acquisition', 'acq-1', 'artifact', 'art-1'])).toEqual(artifact);
  });

  it('invalidates and renders authoritative HTTP values when an unselected acquisition receives a contradicting SignalR terminal event', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();

    const selectedRunning = makeAcquisition({
      acquisitionId: 'acq-selected',
      sampleLabel: 'Selected-Active',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 1,
      expectedPointCount: 10,
      version: 2,
    });
    const unselectedInitial = makeAcquisition({
      acquisitionId: 'acq-unselected',
      sampleLabel: 'Unselected-Other',
      state: 'Running',
      coverageState: 'None',
      receivedPointCount: 0,
      expectedPointCount: 10,
      artifactId: null,
      failureReason: null,
      version: 1,
    });
    const unselectedAuthoritative = makeAcquisition({
      ...unselectedInitial,
      state: 'Failed',
      coverageState: 'Partial',
      receivedPointCount: 4,
      artifactId: 'http-authoritative-artifact',
      failureReason: 'HTTP authoritative failure reason',
      version: 5,
    });

    let unselectedSettled = false;
    let holdListRefetch = false;
    let resolveDeferredList: (() => void) | null = null;

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => {
        if (holdListRefetch) {
          await new Promise<void>((resolve) => {
            resolveDeferredList = resolve;
          });
        }
        return {
          items: [selectedRunning, unselectedSettled ? unselectedAuthoritative : unselectedInitial],
          totalCount: 2,
        };
      }),
      getAcquisition: vi.fn(async (id) =>
        id === unselectedAuthoritative.acquisitionId ? unselectedAuthoritative : selectedRunning,
      ),
      getSpectrum: vi.fn(async (id) => ({
        acquisitionId: id,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => selectedRunning),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'cs-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-selected');
      expect(result.current.acquisitions).toHaveLength(2);
    });

    const listCallsBefore = vi.mocked(apiClient.listAcquisitions).mock.calls.length;
    unselectedSettled = true;
    holdListRefetch = true;

    // SignalR pushes a contradicting terminal event for the UNSELECTED acquisition.
    act(() => {
      realtime.emitAcquisitionUpdated({
        acquisitionId: 'acq-unselected',
        instrumentId: 'inst-phoenix-1',
        state: 'Completed', // contradicts HTTP Failed!
        stateName: 'Completed',
        coverageState: 'Full', // contradicts HTTP Partial!
        coverageStateName: 'Full',
        receivedPointCount: 10,
        expectedPointCount: 10,
        artifactId: 'spoofed-signalr-artifact',
        failureReason: 'spoofed-signalr-failure',
        sampleLabel: 'Unselected-Other',
        version: 99,
        updatedAtUtc: '2026-12-25T10:05:00Z',
      });
    });

    // While HTTP refetch is still pending, SignalR payload MUST NOT overwrite authoritative fields.
    await waitFor(() => {
      expect(vi.mocked(apiClient.listAcquisitions).mock.calls.length).toBeGreaterThan(listCallsBefore);
    });
    const beforeResolve = result.current.acquisitions.find((a) => a.acquisitionId === 'acq-unselected');
    expect(beforeResolve?.state).toBe('Running');
    expect(beforeResolve?.artifactId).toBeNull();
    expect(beforeResolve?.failureReason).toBeNull();

    // Release authoritative HTTP refetch.
    holdListRefetch = false;
    await act(async () => {
      resolveDeferredList?.();
    });

    await waitFor(() => {
      const updated = result.current.acquisitions.find((a) => a.acquisitionId === 'acq-unselected');
      expect(updated?.state).toBe('Failed');
      expect(updated?.coverageState).toBe('Partial');
      expect(updated?.artifactId).toBe('http-authoritative-artifact');
      expect(updated?.failureReason).toBe('HTTP authoritative failure reason');
      expect(updated?.receivedPointCount).toBe(4);
    });
  });

  it('stores live spectrum preview chunks in [acquisition, id, preview] without mutating persisted spectrum or authoritative detail', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();

    const runningAcq = makeAcquisition({
      acquisitionId: 'acq-live',
      sampleLabel: 'Live-Preview-Sample',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 1,
      expectedPointCount: 4,
      artifactId: 'persisted-art-0',
      failureReason: null,
      version: 2,
    });
    const persistedSpectrum: AcquisitionSpectrumResult = {
      acquisitionId: 'acq-live',
      artifactId: 'persisted-art-0',
      isPartial: true,
      pointCount: 1,
      xUnit: 'nm',
      yUnit: 'A',
      points: [{ wavelengthNm: 600, signalValue: 0.11 }],
    };

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [runningAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => runningAcq),
      getSpectrum: vi.fn(async () => persistedSpectrum),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => runningAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(async () => ({
        accepted: true,
        succeeded: true,
        connectionSessionId: 'cs-2',
        connectionGeneration: 2,
        instrumentLinkState: 'CONNECTED',
        detail: null,
      })),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-live');
      expect(result.current.spectrum?.points).toHaveLength(1);
    });

    act(() => {
      realtime.emitSpectrumChunkStaged({
        acquisitionId: 'acq-live',
        startIndex: 0,
        points: [
          { wavelengthNm: 600, signalValue: 0.11 },
          { wavelengthNm: 598, signalValue: 0.25 },
          { wavelengthNm: 596, signalValue: 0.39 },
        ],
        totalReceivedPoints: 3,
      });
    });

    await waitFor(() => {
      expect(result.current.isLivePreview).toBe(true);
      expect(result.current.spectrum?.points).toHaveLength(3);
    });

    // Dedicated preview cache entry holds the streamed preview increments.
    expect(queryClient.getQueryData<AcquisitionSpectrumResult>(['acquisition', 'acq-live', 'preview'])).toMatchObject({
      acquisitionId: 'acq-live',
      isPartial: true,
      pointCount: 3,
      points: [
        { wavelengthNm: 600, signalValue: 0.11 },
        { wavelengthNm: 598, signalValue: 0.25 },
        { wavelengthNm: 596, signalValue: 0.39 },
      ],
    });

    // Persisted spectrum query cache MUST remain untouched by preview chunks.
    expect(queryClient.getQueryData(['acquisition', 'acq-live', 'spectrum'])).toEqual(persistedSpectrum);

    // Authoritative detail and list caches MUST remain untouched.
    expect(queryClient.getQueryData(['acquisition', 'acq-live', 'detail'])).toEqual(runningAcq);
    expect(queryClient.getQueryData(['acquisitions', 'list'])).toEqual({
      items: [runningAcq],
      totalCount: 1,
    });
  });

  it('uses authoritative instrumentId without hardcoded fallback and sends localized stop reason', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();
    const rebuildInstrumentSession = vi.fn(async () => ({
      accepted: true,
      succeeded: true,
      connectionSessionId: 'cs-2',
      connectionGeneration: 2,
      instrumentLinkState: 'CONNECTED',
      detail: null,
    }));
    const stopAcquisition = vi.fn(async (_id: string, _reason?: string) => undefined);
    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus('inst-lab-42')),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(),
      getSpectrum: vi.fn(),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(),
      stopAcquisition,
      rebuildInstrumentSession,
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.systemStatus?.instrumentId).toBe('inst-lab-42');
    });

    await act(async () => {
      await result.current.handleRebuildInstrumentSession('Check');
      await result.current.handleStopScan('acq-9');
    });

    expect(rebuildInstrumentSession).toHaveBeenCalledWith({
      instrumentId: 'inst-lab-42',
      reason: 'Check',
    });
    expect(stopAcquisition).toHaveBeenCalledWith('acq-9', expect.any(String));
    expect(stopAcquisition.mock.calls[0]?.[1]).not.toBe('Operator clicked Stop in Workbench');
  });

  it('omits instrumentId on rebuild when system status has not loaded yet', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();
    const rebuildInstrumentSession = vi.fn(async () => ({
      accepted: true,
      succeeded: true,
      connectionSessionId: 'cs-2',
      connectionGeneration: 2,
      instrumentLinkState: 'CONNECTED',
      detail: null,
    }));
    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => {
        throw new Error('offline');
      }),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [], totalCount: 0 })),
      getAcquisition: vi.fn(),
      getSpectrum: vi.fn(),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession,
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await act(async () => {
      await result.current.handleRebuildInstrumentSession('Recover');
    });

    expect(rebuildInstrumentSession).toHaveBeenCalledWith({ reason: 'Recover' });
  });

  it('merges non-zero startIndex and out-of-order chunks onto the HTTP spectrum baseline without dropping points', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();

    const runningAcq = makeAcquisition({
      acquisitionId: 'acq-baseline',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 3,
      expectedPointCount: 6,
      version: 2,
    });
    const persistedSpectrum: AcquisitionSpectrumResult = {
      acquisitionId: 'acq-baseline',
      artifactId: null,
      isPartial: true,
      pointCount: 3,
      xUnit: 'nm',
      yUnit: 'A',
      points: [
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
        { wavelengthNm: 596, signalValue: 0.3 },
      ],
    };

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [runningAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => runningAcq),
      getSpectrum: vi.fn(async () => persistedSpectrum),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => runningAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.spectrum?.points).toHaveLength(3);
    });

    // Out-of-order chunk at index 5 arrives before index 3..4.
    act(() => {
      realtime.emitSpectrumChunkStaged({
        acquisitionId: 'acq-baseline',
        startIndex: 5,
        points: [{ wavelengthNm: 590, signalValue: 0.6 }],
        totalReceivedPoints: 6,
      });
      realtime.emitSpectrumChunkStaged({
        acquisitionId: 'acq-baseline',
        startIndex: 3,
        points: [
          { wavelengthNm: 594, signalValue: 0.4 },
          { wavelengthNm: 592, signalValue: 0.5 },
        ],
        totalReceivedPoints: 6,
      });
    });

    await waitFor(() => {
      expect(result.current.isLivePreview).toBe(true);
      expect(result.current.spectrum?.pointCount).toBe(6);
      expect(result.current.spectrum?.points).toEqual([
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
        { wavelengthNm: 596, signalValue: 0.3 },
        { wavelengthNm: 594, signalValue: 0.4 },
        { wavelengthNm: 592, signalValue: 0.5 },
        { wavelengthNm: 590, signalValue: 0.6 },
      ]);
    });

    // Persisted spectrum cache stays untouched.
    expect(queryClient.getQueryData(['acquisition', 'acq-baseline', 'spectrum'])).toEqual(persistedSpectrum);
  });

  it('clears stale preview on SignalR reconnect so newer HTTP spectrum is never shadowed', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();

    const runningAcq = makeAcquisition({
      acquisitionId: 'acq-reconnect',
      state: 'Running',
      coverageState: 'Partial',
      receivedPointCount: 2,
      expectedPointCount: 5,
      version: 2,
    });
    let currentSpectrum: AcquisitionSpectrumResult = {
      acquisitionId: 'acq-reconnect',
      artifactId: null,
      isPartial: true,
      pointCount: 2,
      xUnit: 'nm',
      yUnit: 'A',
      points: [
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
      ],
    };

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items: [runningAcq], totalCount: 1 })),
      getAcquisition: vi.fn(async () => runningAcq),
      getSpectrum: vi.fn(async () => currentSpectrum),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => runningAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.spectrum?.points).toHaveLength(2);
    });

    act(() => {
      realtime.emitSpectrumChunkStaged({
        acquisitionId: 'acq-reconnect',
        startIndex: 0,
        points: [
          { wavelengthNm: 600, signalValue: 0.1 },
          { wavelengthNm: 598, signalValue: 0.2 },
        ],
        totalReceivedPoints: 2,
      });
    });

    await waitFor(() => {
      expect(result.current.isLivePreview).toBe(true);
    });

    // Server advances while disconnected.
    currentSpectrum = {
      acquisitionId: 'acq-reconnect',
      artifactId: null,
      isPartial: true,
      pointCount: 4,
      xUnit: 'nm',
      yUnit: 'A',
      points: [
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
        { wavelengthNm: 596, signalValue: 0.3 },
        { wavelengthNm: 594, signalValue: 0.4 },
      ],
    };

    act(() => {
      realtime.emitReconnected();
    });

    await waitFor(() => {
      expect(result.current.isLivePreview).toBe(false);
      expect(result.current.spectrum?.points).toHaveLength(4);
    });

    // Next chunk after reconnect merges onto the refreshed 4-point HTTP baseline.
    act(() => {
      realtime.emitSpectrumChunkStaged({
        acquisitionId: 'acq-reconnect',
        startIndex: 4,
        points: [{ wavelengthNm: 592, signalValue: 0.5 }],
        totalReceivedPoints: 5,
      });
    });

    await waitFor(() => {
      expect(result.current.spectrum?.points).toEqual([
        { wavelengthNm: 600, signalValue: 0.1 },
        { wavelengthNm: 598, signalValue: 0.2 },
        { wavelengthNm: 596, signalValue: 0.3 },
        { wavelengthNm: 594, signalValue: 0.4 },
        { wavelengthNm: 592, signalValue: 0.5 },
      ]);
    });
  });

  it('triggers compensating resync and switches selection/subscription when an unknown acquisition event arrives', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();

    const oldAcq = makeAcquisition({ acquisitionId: 'acq-old', state: 'Completed', version: 3 });
    const newAcq = makeAcquisition({ acquisitionId: 'acq-external', state: 'Running', version: 1 });
    let items = [oldAcq];

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus()),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items, totalCount: items.length })),
      getAcquisition: vi.fn(async (id) => items.find((item) => item.acquisitionId === id) ?? oldAcq),
      getSpectrum: vi.fn(async (id) => ({
        acquisitionId: id,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => newAcq),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession: vi.fn(),
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-old');
    });

    items = [newAcq, oldAcq];
    act(() => {
      realtime.emitAcquisitionUpdated({
        acquisitionId: 'acq-external',
        instrumentId: 'inst-phoenix-1',
        state: 'Running',
        stateName: 'Running',
        coverageState: 'None',
        coverageStateName: 'None',
        receivedPointCount: 0,
        expectedPointCount: 10,
        artifactId: null,
        failureReason: null,
        sampleLabel: 'External',
        version: 1,
        updatedAtUtc: '2026-12-25T10:10:00Z',
      });
    });

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-external');
      expect(realtime.client.subscribeAcquisition).toHaveBeenCalledWith('acq-external');
    });
  });

  it('syncs selection, acquisition subscription, instrument subscription, and rebuild ref on direct query cache refreshes', async () => {
    const queryClient = createWorkbenchQueryClient({ retry: false });
    const realtime = createFakeRealtime();
    const rebuildInstrumentSession = vi.fn(async () => ({
      accepted: true,
      succeeded: true,
      connectionSessionId: 'cs-2',
      connectionGeneration: 2,
      instrumentLinkState: 'CONNECTED',
      detail: null,
    }));

    const oldAcq = makeAcquisition({ acquisitionId: 'acq-1', state: 'Completed', version: 2 });
    const externalActive = makeAcquisition({ acquisitionId: 'acq-2', state: 'Running', version: 1 });
    let items = [oldAcq];
    let currentInstrumentId = 'inst-alpha';

    const apiClient: FlowPilotApiClient = {
      getSystemStatus: vi.fn(async () => makeStatus(currentInstrumentId)),
      confirmRecovery: vi.fn(async () => undefined),
      listAcquisitions: vi.fn(async () => ({ items, totalCount: items.length })),
      getAcquisition: vi.fn(async (id) => items.find((item) => item.acquisitionId === id) ?? oldAcq),
      getSpectrum: vi.fn(async (id) => ({
        acquisitionId: id,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      })),
      getArtifactInfo: vi.fn(async () => null),
      startAcquisition: vi.fn(async () => externalActive),
      stopAcquisition: vi.fn(async () => undefined),
      rebuildInstrumentSession,
    };

    const { result } = renderHook(
      () => useAcquisitionConsole({ apiClient, realtimeClient: realtime.client }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-1');
      expect(realtime.client.subscribeInstrument).toHaveBeenCalledWith('inst-alpha');
    });

    items = [externalActive, oldAcq];
    currentInstrumentId = 'inst-beta';

    await act(async () => {
      await queryClient.invalidateQueries({ queryKey: ['acquisitions', 'list'], exact: true });
      await queryClient.invalidateQueries({ queryKey: ['acquisitions', 'status'], exact: true });
    });

    await waitFor(() => {
      expect(result.current.selectedDetail?.acquisitionId).toBe('acq-2');
      expect(realtime.client.subscribeAcquisition).toHaveBeenCalledWith('acq-2');
      expect(realtime.client.unsubscribeInstrument).toHaveBeenCalledWith('inst-alpha');
      expect(realtime.client.subscribeInstrument).toHaveBeenCalledWith('inst-beta');
    });

    await act(async () => {
      await result.current.handleRebuildInstrumentSession('After switch');
    });

    expect(rebuildInstrumentSession).toHaveBeenCalledWith({
      instrumentId: 'inst-beta',
      reason: 'After switch',
    });
  });

  it('normalizes legacy numeric acquisition and coverage enum values from HTTP and SignalR', async () => {
    expect(normalizeAcquisitionState(2)).toBe('Running');
    expect(normalizeAcquisitionState(3)).toBe('Completing');
    expect(normalizeAcquisitionState(4)).toBe('Completed');
    expect(normalizeCoverageState(1)).toBe('Partial');
    expect(isActiveAcquisitionState(normalizeAcquisitionState(2))).toBe(true);
    expect(isTerminalAcquisitionState(normalizeAcquisitionState(4))).toBe(true);

    const legacyRecord = {
      ...makeAcquisition({ acquisitionId: 'acq-legacy' }),
      state: 2,
      coverageState: 1,
    };
    const fetchMock = vi.fn(async () =>
      new Response(JSON.stringify({ totalCount: 1, items: [legacyRecord] }), {
        status: 200,
        headers: { 'content-type': 'application/json' },
      }),
    );

    const httpApi = createHttpApiClient(fetchMock);
    const list = await httpApi.listAcquisitions();
    expect(list.items[0].state).toBe('Running');
    expect(list.items[0].coverageState).toBe('Partial');
  });
});
