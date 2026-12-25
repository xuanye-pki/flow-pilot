import { act, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClientProvider } from '@tanstack/react-query';
import { expect, it, vi } from 'vitest';
import { createWorkbenchQueryClient } from '../infrastructure/query/queryClient';
import { TopToolbar } from './TopToolbar';
import { useAcquisitionConsole } from '../features/measurement/useAcquisitionConsole';
import type { FlowPilotApiClient } from '../features/measurement/acquisitionApi';
import type {
  AcquisitionRealtimeClient,
  InstrumentTelemetryUpdatedHubEvent,
} from '../features/measurement/acquisitionRealtime';
import type { InstrumentTelemetry, SystemStatusResponse } from '../features/measurement/recoveryTypes';

function makeStatus(
  instrumentId: string,
  telemetry: InstrumentTelemetry | null,
): SystemStatusResponse {
  return {
    instrumentId,
    canAcceptNewWork: true,
    serverPermit: {
      canAcceptNewWork: true,
      hasUnknownOperation: false,
      unknownOperationId: null,
      requiresOperatorConfirmation: false,
      lastGateReason: null,
    },
    deviceHostReadiness: {
      instrumentLinkState: 'CONNECTED',
      instrumentState: 'Idle',
      canExecuteNewScan: true,
      blockingReasons: [],
      pendingSpoolChunks: 0,
      activeOperationId: null,
    },
    telemetry,
  } as unknown as SystemStatusResponse;
}

function makeTelemetry(wavelengthNm: number, observedAtUtc: string): InstrumentTelemetry {
  return {
    wavelengthNm,
    measurementValue: 0.25,
    ordinateUnit: 'A',
    sampleAdc: null,
    referenceAdc: null,
    slitWidthNm: 1,
    slitUnit: 'nm',
    uvLampOn: true,
    visibleLampOn: false,
    observedAtUtc,
  };
}

function createMockRealtime() {
  let telemetryHandler: ((evt: InstrumentTelemetryUpdatedHubEvent) => void) | null = null;
  let reconnectingHandler: (() => void) | null = null;
  let reconnectedHandler: (() => void) | null = null;
  let closeHandler: (() => void) | null = null;

  const client: AcquisitionRealtimeClient = {
    start: vi.fn().mockResolvedValue(undefined),
    stop: vi.fn().mockResolvedValue(undefined),
    subscribeInstrument: vi.fn().mockResolvedValue(undefined),
    unsubscribeInstrument: vi.fn().mockResolvedValue(undefined),
    subscribeAcquisition: vi.fn().mockResolvedValue(undefined),
    unsubscribeAcquisition: vi.fn().mockResolvedValue(undefined),
    onAcquisitionUpdated: () => () => {},
    onSpectrumChunkStaged: () => () => {},
    onSystemStatusChanged: () => () => {},
    onInstrumentTelemetryUpdated: (h) => {
      telemetryHandler = h;
      return () => {
        telemetryHandler = null;
      };
    },
    onReconnecting: (h) => {
      reconnectingHandler = h;
      return () => {
        reconnectingHandler = null;
      };
    },
    onReconnected: (h) => {
      reconnectedHandler = h;
      return () => {
        reconnectedHandler = null;
      };
    },
    onClose: (h) => {
      closeHandler = h;
      return () => {
        closeHandler = null;
      };
    },
  };

  return {
    client,
    emitTelemetry: (evt: InstrumentTelemetryUpdatedHubEvent) => telemetryHandler?.(evt),
    emitReconnecting: () => reconnectingHandler?.(),
    emitReconnected: () => reconnectedHandler?.(),
    emitClose: () => closeHandler?.(),
  };
}

function Harness({
  apiClient,
  realtimeClient,
}: {
  apiClient: FlowPilotApiClient;
  realtimeClient: AcquisitionRealtimeClient;
}) {
  const runtime = useAcquisitionConsole({ apiClient, realtimeClient });
  return (
    <TopToolbar
      collapsed={false}
      dark={false}
      dense={false}
      desktop={false}
      offlineWorkflow={false}
      runtime={runtime}
      onToggleDensity={() => {}}
      onToggleTheme={() => {}}
    />
  );
}

function renderHarness(apiClient: FlowPilotApiClient, realtimeClient: AcquisitionRealtimeClient) {
  const queryClient = createWorkbenchQueryClient({ retry: false });
  return render(
    <QueryClientProvider client={queryClient}>
      <Harness apiClient={apiClient} realtimeClient={realtimeClient} />
    </QueryClientProvider>,
  );
}

it('hides telemetry readings while SignalR is reconnecting or disconnected and restores after reconnect', async () => {
  const realtime = createMockRealtime();
  const status = makeStatus('inst-a', makeTelemetry(260.25, '2026-12-23T04:00:01.000Z'));
  const apiClient = {
    getSystemStatus: vi.fn().mockResolvedValue(status),
    listAcquisitions: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  } as unknown as FlowPilotApiClient;

  renderHarness(apiClient, realtime.client);

  const readout = () => within(screen.getByRole('status', { name: 'Instrument status' }));
  await waitFor(() => expect(readout().getByText('260.25')).toBeInTheDocument());

  act(() => {
    realtime.emitReconnecting();
  });
  await waitFor(() => expect(readout().queryByText('260.25')).not.toBeInTheDocument());

  act(() => {
    realtime.emitReconnected();
  });
  await waitFor(() => expect(readout().getByText('260.25')).toBeInTheDocument());

  act(() => {
    realtime.emitClose();
  });
  await waitFor(() => expect(readout().queryByText('260.25')).not.toBeInTheDocument());
});

it('does not let a stale HTTP system status snapshot overwrite a newer SignalR telemetry push', async () => {
  const realtime = createMockRealtime();
  let resolveSecondStatus!: (value: SystemStatusResponse) => void;
  const secondStatusPromise = new Promise<SystemStatusResponse>((resolve) => {
    resolveSecondStatus = resolve;
  });

  const apiClient = {
    getSystemStatus: vi
      .fn()
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(300.0, '2026-12-23T04:00:01.000Z')))
      .mockReturnValueOnce(secondStatusPromise),
    listAcquisitions: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  } as unknown as FlowPilotApiClient;

  renderHarness(apiClient, realtime.client);
  const readout = () => within(screen.getByRole('status', { name: 'Instrument status' }));
  await waitFor(() => expect(readout().getByText('300.00')).toBeInTheDocument());

  act(() => {
    realtime.emitTelemetry({
      instrumentId: 'inst-a',
      telemetry: makeTelemetry(310.5, '2026-12-23T04:00:02.000Z'),
      timestampUtc: '2026-12-23T04:00:02.000Z',
    });
  });
  await waitFor(() => expect(readout().getByText('310.50')).toBeInTheDocument());

  await act(async () => {
    resolveSecondStatus(makeStatus('inst-a', makeTelemetry(300.0, '2026-12-23T04:00:01.500Z')));
    await Promise.resolve();
  });
  expect(readout().getByText('310.50')).toBeInTheDocument();
  expect(readout().queryByText('300.00')).not.toBeInTheDocument();
});

it('clears telemetry when SignalR sends null or when instrumentId switches', async () => {
  const realtime = createMockRealtime();
  const apiClient = {
    getSystemStatus: vi
      .fn()
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(250.0, '2026-12-23T04:00:01.000Z')))
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(250.0, '2026-12-23T04:00:01.000Z')))
      .mockResolvedValueOnce(makeStatus('inst-b', null)),
    listAcquisitions: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  } as unknown as FlowPilotApiClient;

  renderHarness(apiClient, realtime.client);
  const readout = () => within(screen.getByRole('status', { name: 'Instrument status' }));
  await waitFor(() => expect(readout().getByText('250.00')).toBeInTheDocument());

  act(() => {
    realtime.emitTelemetry({
      instrumentId: 'inst-a',
      telemetry: null,
      timestampUtc: '2026-12-23T04:00:02.000Z',
    });
  });
  await waitFor(() => expect(readout().queryByText('250.00')).not.toBeInTheDocument());

  // Switching to inst-b with null telemetry keeps readings empty.
  act(() => {
    realtime.emitTelemetry({
      instrumentId: 'inst-a',
      telemetry: makeTelemetry(270.0, '2026-12-23T04:00:03.000Z'),
      timestampUtc: '2026-12-23T04:00:03.000Z',
    });
  });
  await waitFor(() => expect(readout().getByText('270.00')).toBeInTheDocument());

  act(() => {
    realtime.emitReconnected();
  });
  await waitFor(() => expect(readout().queryByText('270.00')).not.toBeInTheDocument());
});

it('keeps telemetry empty when a stale HTTP snapshot finishes after SignalR cleared telemetry', async () => {
  const realtime = createMockRealtime();
  let resolveSecondStatus!: (value: SystemStatusResponse) => void;
  const secondStatusPromise = new Promise<SystemStatusResponse>((resolve) => {
    resolveSecondStatus = resolve;
  });

  const apiClient = {
    getSystemStatus: vi
      .fn()
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(300.0, '2026-12-23T04:00:01.000Z')))
      .mockReturnValueOnce(secondStatusPromise),
    listAcquisitions: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  } as unknown as FlowPilotApiClient;

  renderHarness(apiClient, realtime.client);
  const readout = () => within(screen.getByRole('status', { name: 'Instrument status' }));
  await waitFor(() => expect(readout().getByText('300.00')).toBeInTheDocument());

  act(() => {
    realtime.emitTelemetry({
      instrumentId: 'inst-a',
      telemetry: null,
      timestampUtc: '2026-12-23T04:00:02.000Z',
    });
  });
  await waitFor(() => expect(readout().queryByText('300.00')).not.toBeInTheDocument());

  await act(async () => {
    resolveSecondStatus(makeStatus('inst-a', makeTelemetry(300.0, '2026-12-23T04:00:01.500Z')));
    await Promise.resolve();
  });
  expect(readout().queryByText('300.00')).not.toBeInTheDocument();
});

it('clears stale telemetry when same-instrument HTTP resync returns CONNECTED with null telemetry', async () => {
  const realtime = createMockRealtime();
  const apiClient = {
    getSystemStatus: vi
      .fn()
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(280.0, '2026-12-23T04:00:01.000Z')))
      .mockResolvedValueOnce(makeStatus('inst-a', makeTelemetry(280.0, '2026-12-23T04:00:01.000Z')))
      .mockResolvedValueOnce(makeStatus('inst-a', null)),
    listAcquisitions: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
  } as unknown as FlowPilotApiClient;

  renderHarness(apiClient, realtime.client);
  const readout = () => within(screen.getByRole('status', { name: 'Instrument status' }));
  await waitFor(() => expect(readout().getByText('280.00')).toBeInTheDocument());

  act(() => {
    realtime.emitReconnected();
  });
  await waitFor(() => expect(readout().queryByText('280.00')).not.toBeInTheDocument());
});
