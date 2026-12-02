import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { AcquisitionDetailPanel } from './components/AcquisitionDetailPanel';
import { AcquisitionHistoryList } from './components/AcquisitionHistoryList';
import { PassiveScanPanel } from './components/PassiveScanPanel';
import { InstrumentManagementPanel } from './components/InstrumentManagementPanel';
import { StatusGateBar } from './components/StatusGateBar';
import { ApiError, createHttpApiClient, type FlowPilotApiClient, type RegisteredInstrument } from './services/apiClient';
import {
  createSignalRRealtimeClient,
  type AcquisitionRealtimeClient,
} from './services/realtimeClient';
import {
  isActiveAcquisitionState,
  isTerminalAcquisitionState,
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
  type ConfirmRecoveryPayload,
  type SignalRConnectionState,
  type StartAcquisitionPayload,
  type SystemStatusResponse,
} from './types/api';

export interface AppProps {
  apiClient?: FlowPilotApiClient;
  realtimeClient?: AcquisitionRealtimeClient;
}

function formatError(err: unknown): string {
  if (err instanceof ApiError) {
    return `${err.code}: ${err.message}`;
  }
  if (err instanceof Error) {
    return err.message;
  }
  return 'Unexpected error occurred.';
}

export function App({ apiClient: injectedApi, realtimeClient: injectedRealtime }: AppProps = {}) {
  const api = useMemo(() => injectedApi ?? createHttpApiClient(), [injectedApi]);
  const realtime = useMemo(
    () => injectedRealtime ?? createSignalRRealtimeClient(),
    [injectedRealtime],
  );

  const [serverReachable, setServerReachable] = useState(true);
  const [realtimeState, setRealtimeState] = useState<SignalRConnectionState>('connecting');
  const [systemStatus, setSystemStatus] = useState<SystemStatusResponse | null>(null);
  const [registeredInstruments, setRegisteredInstruments] = useState<RegisteredInstrument[]>([]);
  const [statusError, setStatusError] = useState<string | null>(null);
  const [historyError, setHistoryError] = useState<string | null>(null);
  const [acquisitions, setAcquisitions] = useState<AcquisitionRecord[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [selectedDetail, setSelectedDetail] = useState<AcquisitionRecord | null>(null);
  const [spectrum, setSpectrum] = useState<AcquisitionSpectrumResult | null>(null);
  const [artifactInfo, setArtifactInfo] = useState<ArtifactInfo | null>(null);
  const [isLivePreview, setIsLivePreview] = useState(false);

  const [confirming, setConfirming] = useState(false);
  const [confirmError, setConfirmError] = useState<string | null>(null);
  const [rebuilding, setRebuilding] = useState(false);
  const [rebuildError, setRebuildError] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);
  const [stopping, setStopping] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [actionNotice, setActionNotice] = useState<string | null>(null);

  const selectedIdRef = useRef<string | null>(null);
  const instrumentIdRef = useRef<string>('inst-phoenix-1');
  const resyncGenerationRef = useRef(0);
  const subscribedAcquisitionRef = useRef<string | null>(null);

  useEffect(() => {
    selectedIdRef.current = selectedId;
  }, [selectedId]);

  const loadAuthoritativeDetail = useCallback(
    async (acquisitionId: string) => {
      try {
        const [detail, spec] = await Promise.all([
          api.getAcquisition(acquisitionId),
          api.getSpectrum(acquisitionId),
        ]);

        if (selectedIdRef.current !== acquisitionId) {
          return;
        }

        setSelectedDetail(detail);
        setSpectrum(spec);
        setIsLivePreview(false);

        if (detail.artifactId) {
          const info = await api.getArtifactInfo(acquisitionId);
          if (selectedIdRef.current === acquisitionId) {
            setArtifactInfo(info);
          }
        } else {
          setArtifactInfo(null);
        }
      } catch {
        // Keep previous state; next resync will reconcile.
      }
    },
    [api],
  );

  // Authoritative Resync Invariant:
  // Called on initial mount, browser refresh, SignalR reconnect, confirmation, and manual resync.
  const resyncAll = useCallback(
    async (preferredSelectedId?: string | null) => {
      const generation = ++resyncGenerationRef.current;
      const [statusResult, listResult] = await Promise.allSettled([
        api.getSystemStatus(),
        api.listAcquisitions(50, 0),
      ]);
      if (generation !== resyncGenerationRef.current) return;

      if (statusResult.status === 'fulfilled') {
        setServerReachable(true);
        setSystemStatus(statusResult.value);
        setStatusError(null);
        instrumentIdRef.current = statusResult.value.instrumentId;
      } else {
        setServerReachable(statusResult.reason instanceof ApiError);
        setSystemStatus(null);
        setStatusError(formatError(statusResult.reason));
      }

      if (listResult.status === 'rejected') {
        setHistoryError(formatError(listResult.reason));
        return;
      }

      const list = listResult.value;
      setHistoryError(null);
      setAcquisitions(list.items);
      setTotalCount(list.totalCount);

      const targetId =
        preferredSelectedId ??
        selectedIdRef.current ??
        (list.items.length > 0 ? list.items[0].acquisitionId : null);

      if (targetId) {
        selectedIdRef.current = targetId;
        setSelectedId(targetId);
        await loadAuthoritativeDetail(targetId);
      } else {
        setSelectedDetail(null);
        setSpectrum(null);
        setArtifactInfo(null);
        setIsLivePreview(false);
      }
    },
    [api, loadAuthoritativeDetail],
  );

  // Initial authoritative load + SignalR WebSocket lifecycle.
  useEffect(() => {
    let disposed = false;

    const unsubAcq = realtime.onAcquisitionUpdated((evt) => {
      const nextState = normalizeAcquisitionState(evt.stateName ?? evt.state);
      const nextCoverage = normalizeCoverageState(evt.coverageStateName ?? evt.coverageState);

      setAcquisitions((prev) => {
        const idx = prev.findIndex((a) => a.acquisitionId === evt.acquisitionId);
        if (idx === -1) {
          void resyncAll(selectedIdRef.current);
          return prev;
        }
        const existing = prev[idx];
        if (evt.version < existing.version) {
          return prev;
        }
        const updated: AcquisitionRecord = {
          ...existing,
          state: nextState,
          coverageState: nextCoverage,
          receivedPointCount: evt.receivedPointCount,
          expectedPointCount: evt.expectedPointCount,
          artifactId: evt.artifactId,
          failureReason: evt.failureReason,
          version: evt.version,
          updatedAtUtc: evt.updatedAtUtc,
        };
        const copy = [...prev];
        copy[idx] = updated;
        return copy;
      });

      if (selectedIdRef.current === evt.acquisitionId) {
        setSelectedDetail((prev) => {
          if (!prev || evt.version < prev.version) {
            return prev;
          }
          return {
            ...prev,
            state: nextState,
            coverageState: nextCoverage,
            receivedPointCount: evt.receivedPointCount,
            expectedPointCount: evt.expectedPointCount,
            artifactId: evt.artifactId,
            failureReason: evt.failureReason,
            version: evt.version,
            updatedAtUtc: evt.updatedAtUtc,
          };
        });

        if (isTerminalAcquisitionState(nextState)) {
          // Terminal state reached: immediately perform authoritative HTTP GET resync
          // for persisted .sp spectrum, Artifact SHA-256, and runtime gate state.
          void resyncAll(evt.acquisitionId);
        }
      }
    });

    const unsubChunk = realtime.onSpectrumChunkStaged((evt) => {
      if (selectedIdRef.current !== evt.acquisitionId) {
        return;
      }

      setIsLivePreview(true);
      setSpectrum((prev) => {
        const existingPoints =
          prev && prev.acquisitionId === evt.acquisitionId ? [...prev.points] : [];
        for (let i = 0; i < evt.points.length; i += 1) {
          existingPoints[evt.startIndex + i] = evt.points[i];
        }
        const compacted = existingPoints.filter((p): p is NonNullable<typeof p> => Boolean(p));
        return {
          acquisitionId: evt.acquisitionId,
          artifactId: prev?.artifactId ?? null,
          isPartial: true,
          pointCount: Math.max(evt.totalReceivedPoints, compacted.length),
          xUnit: prev?.xUnit ?? 'nm',
          yUnit: prev?.yUnit ?? 'A',
          points: compacted,
        };
      });
    });

    const unsubStatus = realtime.onSystemStatusChanged(() => {
      if (!disposed) {
        void resyncAll(selectedIdRef.current);
      }
    });

    const unsubReconnecting = realtime.onReconnecting(() => {
      if (!disposed) {
        setRealtimeState('reconnecting');
      }
    });

    const unsubReconnected = realtime.onReconnected(() => {
      if (disposed) {
        return;
      }
      setRealtimeState('connected');
      if (instrumentIdRef.current) void realtime.subscribeInstrument(instrumentIdRef.current);
      if (selectedIdRef.current) {
        void realtime.subscribeAcquisition(selectedIdRef.current);
      }
      // Authoritative resync invariant on SignalR reconnect.
      void resyncAll(selectedIdRef.current);
    });

    const unsubClose = realtime.onClose(() => {
      if (!disposed) {
        setRealtimeState('disconnected');
      }
    });

    void (async () => {
      await resyncAll();
      if (disposed) {
        return;
      }
      try {
        await realtime.start();
        if (disposed) {
          return;
        }
        setRealtimeState('connected');
        if (instrumentIdRef.current) await realtime.subscribeInstrument(instrumentIdRef.current);
        if (selectedIdRef.current) {
          subscribedAcquisitionRef.current = selectedIdRef.current;
          await realtime.subscribeAcquisition(selectedIdRef.current);
        }
        // Compensating authoritative GET closes the race window between initial GET and group subscribe.
        if (!disposed) {
          await resyncAll(selectedIdRef.current);
        }
      } catch {
        if (!disposed) {
          setRealtimeState('disconnected');
        }
      }
    })();

    return () => {
      disposed = true;
      unsubAcq();
      unsubChunk();
      unsubStatus();
      unsubReconnecting();
      unsubReconnected();
      unsubClose();
      void realtime.stop();
    };
  }, [api, realtime, resyncAll]);

  // Keep SignalR acquisition group subscription aligned with selectedId.
  useEffect(() => {
    const prevId = subscribedAcquisitionRef.current;
    if (prevId && prevId !== selectedId) {
      void realtime.unsubscribeAcquisition(prevId);
    }
    if (selectedId) {
      subscribedAcquisitionRef.current = selectedId;
      void realtime.subscribeAcquisition(selectedId);
    } else {
      subscribedAcquisitionRef.current = null;
    }
  }, [realtime, selectedId]);

  const activeAcquisition = useMemo(
    () => acquisitions.find((a) => isActiveAcquisitionState(a.state)) ?? null,
    [acquisitions],
  );

  async function handleConfirmRecovery(payload: ConfirmRecoveryPayload) {
    setConfirming(true);
    setConfirmError(null);
    try {
      await api.confirmRecovery(payload);
      await resyncAll(selectedIdRef.current);
    } catch (err) {
      setConfirmError(formatError(err));
    } finally {
      setConfirming(false);
    }
  }

  async function handleRebuildInstrumentSession(reason?: string) {
    setRebuilding(true);
    setRebuildError(null);
    try {
      await api.rebuildInstrumentSession({
        instrumentId: instrumentIdRef.current,
        reason,
      });
    } catch (err) {
      setRebuildError(formatError(err));
    } finally {
      await resyncAll(selectedIdRef.current);
      setRebuilding(false);
    }
  }

  async function handleStartScan(payload: StartAcquisitionPayload) {
    setStarting(true);
    setActionError(null);
    setActionNotice(null);
    try {
      const created = await api.startAcquisition(payload);
      setAcquisitions((prev) => [
        created,
        ...prev.filter((item) => item.acquisitionId !== created.acquisitionId),
      ]);
      setTotalCount((prev) => prev + 1);
      selectedIdRef.current = created.acquisitionId;
      setSelectedId(created.acquisitionId);
      setSelectedDetail(created);
      setSpectrum({
        acquisitionId: created.acquisitionId,
        artifactId: null,
        isPartial: true,
        pointCount: 0,
        xUnit: 'nm',
        yUnit: 'A',
        points: [],
      });
      setArtifactInfo(null);
      setIsLivePreview(true);
      await realtime.subscribeAcquisition(created.acquisitionId);
      setActionNotice(`Scan accepted (${created.acquisitionId.slice(0, 8)}).`);
    } catch (err) {
      setActionError(formatError(err));
      if (err instanceof ApiError && err.code === 'CurrentInstrumentChanged') {
        await resyncAll(selectedIdRef.current);
      }
    } finally {
      setStarting(false);
    }
  }

  async function handleStopScan(acquisitionId: string) {
    setStopping(true);
    setActionError(null);
    try {
      await api.stopAcquisition(acquisitionId, 'Operator clicked Stop in Web Console');
      setActionNotice('Controlled stop requested; preserving reliable partial spectrum.');
    } catch (err) {
      setActionError(formatError(err));
    } finally {
      setStopping(false);
    }
  }

  function handleSelectAcquisition(acquisitionId: string) {
    selectedIdRef.current = acquisitionId;
    setSelectedId(acquisitionId);
    void loadAuthoritativeDetail(acquisitionId);
  }

  const historicalInstrument = registeredInstruments.find(
    (instrument) => instrument.instrumentId === selectedDetail?.instrumentId);

  return (
    <div className="console-shell">
      <StatusGateBar
        serverReachable={serverReachable}
        realtimeState={realtimeState}
        systemStatus={systemStatus}
        statusError={statusError}
        confirming={confirming}
        confirmError={confirmError}
        hasActiveAcquisition={Boolean(activeAcquisition)}
        rebuilding={rebuilding}
        rebuildError={rebuildError}
        onConfirmRecovery={handleConfirmRecovery}
        onRebuildInstrumentSession={handleRebuildInstrumentSession}
        onManualResync={() => void resyncAll(selectedIdRef.current)}
      />

      <main className="console-main">
        {import.meta.env.DEV && <a href="/chianti-replay">Chianti single-sample analysis</a>}
        {api.instruments && systemStatus?.instrumentSelection && (
          <InstrumentManagementPanel api={api.instruments} selection={systemStatus.instrumentSelection}
            instruments={registeredInstruments} onInstrumentsChanged={setRegisteredInstruments}
            onSelectionChanged={() => resyncAll(selectedIdRef.current)} />
        )}
        <PassiveScanPanel
          instrumentId={systemStatus?.instrumentId ?? 'inst-phoenix-1'}
          instrumentLabel={systemStatus?.currentInstrument
            ? `${systemStatus.currentInstrument.displayName ?? 'Current instrument'} · ${systemStatus.currentInstrument.serialNumber}`
            : systemStatus?.instrumentSelection ? 'No instrument selected' : undefined}
          canAcceptNewWork={Boolean(systemStatus?.canAcceptNewWork && serverReachable)}
          activeAcquisition={activeAcquisition}
          starting={starting}
          stopping={stopping}
          actionError={actionError}
          actionNotice={actionNotice}
          onStartScan={handleStartScan}
          onStopScan={handleStopScan}
        />

        <div className="workspace-split">
          <AcquisitionHistoryList
            acquisitions={acquisitions}
            totalCount={totalCount}
            error={historyError}
            selectedId={selectedId}
            onSelect={handleSelectAcquisition}
          />

          <AcquisitionDetailPanel
            acquisition={selectedDetail}
            spectrum={spectrum}
            artifactInfo={artifactInfo}
            isLivePreview={isLivePreview}
            instrumentLabel={historicalInstrument
              ? `${historicalInstrument.displayName ?? historicalInstrument.model} · ${historicalInstrument.serialNumber}`
              : undefined}
          />
        </div>
      </main>
    </div>
  );
}
