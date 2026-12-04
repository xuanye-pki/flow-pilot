import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError } from '../../infrastructure/http/apiError';
import type { SignalRConnectionState } from '../../infrastructure/realtime/signalRConnection';
import type { RegisteredInstrument } from '../instruments/instrumentApi';
import { createHttpApiClient, type FlowPilotApiClient } from './acquisitionApi';
import {
  createSignalRRealtimeClient,
  type AcquisitionRealtimeClient,
} from './acquisitionRealtime';
import {
  isActiveAcquisitionState,
  isTerminalAcquisitionState,
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
  type StartAcquisitionPayload,
} from './acquisitionTypes';
import type { ConfirmRecoveryPayload, SystemStatusResponse } from './recoveryTypes';

export interface AcquisitionClients {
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

export function useAcquisitionConsole({ apiClient: injectedApi, realtimeClient: injectedRealtime }: AcquisitionClients = {},
  { enabled = true } = {},
) {
  const api = useMemo(() => injectedApi ?? createHttpApiClient(), [injectedApi]);
  const realtime = useMemo(
    () => enabled ? injectedRealtime ?? createSignalRRealtimeClient() : null,
    [enabled, injectedRealtime],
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

      const activeId = list.items.find((item) => isActiveAcquisitionState(item.state))?.acquisitionId;
      const targetId =
        activeId ??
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
    if (!realtime) return;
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
    if (!realtime) return;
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

  async function handleStartScan(payload: StartAcquisitionPayload): Promise<'accepted' | 'rejected' | 'unknown'> {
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
      await realtime?.subscribeAcquisition(created.acquisitionId);
      setActionNotice(`Scan accepted (${created.acquisitionId.slice(0, 8)}).`);
      return 'accepted';
    } catch (err) {
      setActionError(formatError(err));
      if (err instanceof ApiError && err.code === 'CurrentInstrumentChanged') {
        await resyncAll(selectedIdRef.current);
      }
      return err instanceof ApiError && err.status >= 400 && err.status < 500 ? 'rejected' : 'unknown';
    } finally {
      setStarting(false);
    }
  }

  async function handleStopScan(acquisitionId: string) {
    setStopping(true);
    setActionError(null);
    try {
      await api.stopAcquisition(acquisitionId, 'Operator clicked Stop in Workbench');
      setActionNotice('Controlled stop requested; preserving reliable partial spectrum.');
    } catch (err) {
      setActionError(formatError(err));
    } finally {
      setStopping(false);
    }
  }

  return {
    api, serverReachable, realtimeState, systemStatus, statusError, registeredInstruments, setRegisteredInstruments,
    acquisitions, totalCount, historyError, selectedDetail, spectrum, artifactInfo, isLivePreview,
    activeAcquisition, starting, stopping, actionError, actionNotice, confirming, confirmError, rebuilding, rebuildError,
    handleConfirmRecovery, handleRebuildInstrumentSession, handleStartScan, handleStopScan,
    resync: () => resyncAll(selectedIdRef.current),
  };
}
