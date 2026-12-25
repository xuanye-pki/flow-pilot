import { useCallback, useEffect, useRef, useState, type Dispatch, type RefObject, type SetStateAction } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { SignalRConnectionState } from '../../infrastructure/realtime/signalRConnection';
import { acquisitionQueryKeys } from './acquisitionQueries';
import type { AcquisitionRealtimeClient } from './acquisitionRealtime';
import {
  isTerminalAcquisitionState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
} from './acquisitionTypes';
import type { InstrumentTelemetry, SystemStatusResponse } from './recoveryTypes';
import type { TelemetrySyncBridge } from './useAcquisitionQueries';

export interface UseAcquisitionRealtimeOptions {
  realtime: AcquisitionRealtimeClient | null;
  selectedId: string | null;
  selectedIdRef: RefObject<string | null>;
  instrumentIdRef: RefObject<string | null>;
  acquisitionsRef: RefObject<AcquisitionRecord[]>;
  setLivePreviewAcquisitionId: Dispatch<SetStateAction<string | null>>;
  resyncAll: (preferredSelectedId?: string | null, options?: { reuseInFlight?: boolean }) => Promise<unknown>;
  telemetryBridgeRef: RefObject<TelemetrySyncBridge | null>;
  onInitialSyncCompleteRef: RefObject<(() => Promise<void>) | null>;
}

export function useAcquisitionRealtime({
  realtime,
  selectedId,
  selectedIdRef,
  instrumentIdRef,
  acquisitionsRef,
  setLivePreviewAcquisitionId,
  resyncAll,
  telemetryBridgeRef,
  onInitialSyncCompleteRef,
}: UseAcquisitionRealtimeOptions) {
  const queryClient = useQueryClient();
  const [realtimeState, setRealtimeState] = useState<SignalRConnectionState>('connecting');
  const [instrumentTelemetry, setInstrumentTelemetry] = useState<InstrumentTelemetry | null>(null);

  const telemetryInstrumentIdRef = useRef<string | null>(null);
  const telemetryObservedAtMsRef = useRef<number | null>(null);
  const telemetryEventSeqRef = useRef(0);
  const subscribedAcquisitionRef = useRef<string | null>(null);

  const applyInstrumentTelemetry = useCallback(
    (
      instrumentId: string | null,
      telemetry: InstrumentTelemetry | null,
      options?: { forceClearOnNull?: boolean; fromRealtime?: boolean },
    ) => {
      if (instrumentId && telemetryInstrumentIdRef.current !== instrumentId) {
        telemetryInstrumentIdRef.current = instrumentId;
        telemetryObservedAtMsRef.current = null;
      }

      if (telemetry === null) {
        if (options?.forceClearOnNull) {
          if (options.fromRealtime) {
            telemetryEventSeqRef.current += 1;
          }
          setInstrumentTelemetry(null);
        }
        return;
      }

      const parsedObservedAt = telemetry.observedAtUtc ? Date.parse(telemetry.observedAtUtc) : Number.NaN;
      const hasValidTimestamp = Number.isFinite(parsedObservedAt);
      const currentObservedAt = telemetryObservedAtMsRef.current;

      if (currentObservedAt !== null && (!hasValidTimestamp || parsedObservedAt < currentObservedAt)) {
        return;
      }

      if (hasValidTimestamp) {
        telemetryObservedAtMsRef.current = parsedObservedAt;
      }
      if (options?.fromRealtime) {
        telemetryEventSeqRef.current += 1;
      }
      setInstrumentTelemetry(telemetry);
    },
    [],
  );

  const reconcileStatusTelemetry = useCallback(
    (status: SystemStatusResponse | null, seqAtStart: number) => {
      if (!status) {
        applyInstrumentTelemetry(null, null, { forceClearOnNull: true });
        return;
      }

      const nextInstrumentId = status.instrumentId;
      const instrumentChanged =
        telemetryInstrumentIdRef.current !== null &&
        telemetryInstrumentIdRef.current !== nextInstrumentId;
      const connected = status.deviceHostReadiness.instrumentLinkState === 'CONNECTED';
      if (instrumentChanged) {
        telemetryInstrumentIdRef.current = nextInstrumentId;
        telemetryObservedAtMsRef.current = null;
        setInstrumentTelemetry(null);
        applyInstrumentTelemetry(
          nextInstrumentId,
          connected ? (status.telemetry ?? null) : null,
          { forceClearOnNull: true },
        );
      } else if (telemetryEventSeqRef.current === seqAtStart) {
        applyInstrumentTelemetry(
          nextInstrumentId,
          connected ? (status.telemetry ?? null) : null,
          { forceClearOnNull: true },
        );
      }
    },
    [applyInstrumentTelemetry],
  );

  useEffect(() => {
    telemetryBridgeRef.current = {
      getSeq: () => telemetryEventSeqRef.current,
      onStatusSynced: reconcileStatusTelemetry,
    };
  }, [reconcileStatusTelemetry, telemetryBridgeRef]);

  // Initial authoritative load + SignalR WebSocket lifecycle.
  useEffect(() => {
    if (!realtime) return;
    let disposed = false;

    const unsubAcq = realtime.onAcquisitionUpdated((evt) => {
      const isSelected = selectedIdRef.current === evt.acquisitionId;

      if (isTerminalAcquisitionState(evt.state)) {
        if (isSelected) {
          // Terminal state reached for selected acquisition: authoritative HTTP resync
          // refetches status, list, persisted .sp spectrum, Artifact SHA-256, and reconciles preview.
          void resyncAll(evt.acquisitionId);
        } else {
          // Terminal state reached for any unselected acquisition: invalidate list/status
          // and persisted acquisition queries so displayed values come strictly from HTTP.
          void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.list, exact: true });
          void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.status, exact: true });
          void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.detail(evt.acquisitionId), exact: true });
          void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.spectrum(evt.acquisitionId), exact: true });
          void queryClient.invalidateQueries({
            queryKey: [...acquisitionQueryKeys.all(evt.acquisitionId), 'artifact'],
          });
        }
        return;
      }

      // SignalR never directly overwrites authoritative acquisition fields in state or query cache.
      void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.list, exact: true });
      if (isSelected) {
        void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.detail(evt.acquisitionId), exact: true });
      }
    });

    const unsubChunk = realtime.onSpectrumChunkStaged((evt) => {
      if (selectedIdRef.current !== evt.acquisitionId) {
        return;
      }

      setLivePreviewAcquisitionId(evt.acquisitionId);
      queryClient.setQueryData<AcquisitionSpectrumResult>(
        acquisitionQueryKeys.preview(evt.acquisitionId),
        (prev) => {
          const existingPoints =
            prev && prev.acquisitionId === evt.acquisitionId ? [...prev.points] : [];
          for (let i = 0; i < evt.points.length; i += 1) {
            existingPoints[evt.startIndex + i] = evt.points[i];
          }
          const compacted = existingPoints.filter((p): p is NonNullable<typeof p> => Boolean(p));
          const selectedAcq = acquisitionsRef.current.find((a) => a.acquisitionId === evt.acquisitionId);
          const fallbackUnit = selectedAcq?.resultUnit ?? selectedAcq?.methodSnapshot.resultUnit ?? 'A';
          return {
            acquisitionId: evt.acquisitionId,
            artifactId: null,
            isPartial: true,
            pointCount: Math.max(evt.totalReceivedPoints, compacted.length),
            xUnit: prev?.xUnit ?? 'nm',
            yUnit: evt.yUnit ?? prev?.yUnit ?? fallbackUnit,
            points: compacted,
          };
        },
      );
    });

    const unsubStatus = realtime.onSystemStatusChanged(() => {
      if (!disposed) {
        void resyncAll(selectedIdRef.current);
      }
    });

    const unsubTelemetry = realtime.onInstrumentTelemetryUpdated?.((evt) => {
      if (disposed) {
        return;
      }
      if (!instrumentIdRef.current || evt.instrumentId === instrumentIdRef.current) {
        applyInstrumentTelemetry(evt.instrumentId, evt.telemetry ?? null, {
          forceClearOnNull: true,
          fromRealtime: true,
        });
      }
    }) ?? (() => {});

    const unsubReconnecting = realtime.onReconnecting(() => {
      if (!disposed) {
        setRealtimeState('reconnecting');
        applyInstrumentTelemetry(null, null, { forceClearOnNull: true, fromRealtime: true });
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
        applyInstrumentTelemetry(null, null, { forceClearOnNull: true, fromRealtime: true });
      }
    });

    void (async () => {
      await resyncAll(undefined, { reuseInFlight: true });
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
          applyInstrumentTelemetry(null, null, { forceClearOnNull: true, fromRealtime: true });
        }
      }
      if (!disposed && onInitialSyncCompleteRef.current) {
        await onInitialSyncCompleteRef.current();
      }
    })();

    return () => {
      disposed = true;
      unsubAcq();
      unsubChunk();
      unsubStatus();
      unsubTelemetry();
      unsubReconnecting();
      unsubReconnected();
      unsubClose();
      void realtime.stop();
    };
  }, [
    acquisitionsRef,
    applyInstrumentTelemetry,
    instrumentIdRef,
    onInitialSyncCompleteRef,
    queryClient,
    realtime,
    resyncAll,
    selectedIdRef,
    setLivePreviewAcquisitionId,
  ]);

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

  return {
    realtimeState,
    instrumentTelemetry,
  };
}
