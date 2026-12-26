import { useMemo, useRef } from 'react';
import { createHttpApiClient, type FlowPilotApiClient } from './acquisitionApi';
import {
  createSignalRRealtimeClient,
  type AcquisitionRealtimeClient,
} from './acquisitionRealtime';
import {
  PENDING_SCAN_STORAGE_KEY,
  useAcquisitionActions,
  type PendingScanSubmission,
} from './useAcquisitionActions';
import { useAcquisitionQueries, type TelemetrySyncBridge } from './useAcquisitionQueries';
import { useAcquisitionRealtime } from './useAcquisitionRealtime';

export { PENDING_SCAN_STORAGE_KEY, type PendingScanSubmission };

export interface AcquisitionClients {
  apiClient?: FlowPilotApiClient;
  realtimeClient?: AcquisitionRealtimeClient;
}

export function useAcquisitionConsole(
  { apiClient: injectedApi, realtimeClient: injectedRealtime }: AcquisitionClients = {},
  { enabled = true } = {},
) {
  const api = useMemo(() => injectedApi ?? createHttpApiClient(), [injectedApi]);
  const realtime = useMemo(
    () => (enabled ? (injectedRealtime ?? createSignalRRealtimeClient()) : null),
    [enabled, injectedRealtime],
  );

  const telemetryBridgeRef = useRef<TelemetrySyncBridge | null>(null);
  const onInitialSyncCompleteRef = useRef<(() => Promise<void>) | null>(null);

  const queries = useAcquisitionQueries({
    api,
    enabled,
    telemetryBridgeRef,
  });

  const realtimeSlice = useAcquisitionRealtime({
    realtime,
    selectedId: queries.selectedId,
    instrumentId: queries.instrumentId,
    selectedIdRef: queries.selectedIdRef,
    instrumentIdRef: queries.instrumentIdRef,
    acquisitionsRef: queries.acquisitionsRef,
    applySpectrumChunk: queries.applySpectrumChunk,
    resetPreview: queries.resetPreview,
    resyncAll: queries.resyncAll,
    telemetryBridgeRef,
    onInitialSyncCompleteRef,
  });

  const actions = useAcquisitionActions({
    api,
    realtime,
    enabled,
    selectedIdRef: queries.selectedIdRef,
    instrumentIdRef: queries.instrumentIdRef,
    acquisitionsRef: queries.acquisitionsRef,
    setSelectedId: queries.setSelectedId,
    initializeLivePreview: queries.initializeLivePreview,
    resyncAll: queries.resyncAll,
    onInitialSyncCompleteRef,
  });

  return {
    api,
    serverReachable: queries.serverReachable,
    realtimeState: realtimeSlice.realtimeState,
    systemStatus: queries.systemStatus,
    instrumentTelemetry: realtimeSlice.instrumentTelemetry,
    statusError: queries.statusError,
    registeredInstruments: queries.registeredInstruments,
    setRegisteredInstruments: queries.setRegisteredInstruments,
    acquisitions: queries.acquisitions,
    totalCount: queries.totalCount,
    historyError: queries.historyError,
    selectedDetail: queries.selectedDetail,
    spectrum: queries.spectrum,
    artifactInfo: queries.artifactInfo,
    isLivePreview: queries.isLivePreview,
    activeAcquisition: queries.activeAcquisition,
    starting: actions.starting,
    stopping: actions.stopping,
    actionError: actions.actionError,
    actionNotice: actions.actionNotice,
    pendingUnknownScan: actions.pendingUnknownScan,
    reconcilingPendingScan: actions.reconcilingPendingScan,
    confirming: actions.confirming,
    confirmError: actions.confirmError,
    rebuilding: actions.rebuilding,
    rebuildError: actions.rebuildError,
    handleConfirmRecovery: actions.handleConfirmRecovery,
    handleRebuildInstrumentSession: actions.handleRebuildInstrumentSession,
    handleStartScan: actions.handleStartScan,
    handleReconcilePendingScan: actions.handleReconcilePendingScan,
    handleRetryPendingScan: actions.handleRetryPendingScan,
    handleStopScan: actions.handleStopScan,
    resync: async () => {
      await queries.resyncAll(queries.selectedIdRef.current);
    },
  };
}
