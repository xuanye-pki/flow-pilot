import { useCallback, useEffect, useRef, useState, type RefObject } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { SignalRConnectionState } from '../../infrastructure/realtime/signalRConnection';
import { acquisitionQueryKeys } from './acquisitionQueries';
import type { AcquisitionRealtimeClient } from './acquisitionRealtime';
import {
  isTerminalAcquisitionState,
  normalizeAcquisitionState,
  type AcquisitionRecord,
  type SpectrumChunkStagedHubEvent,
} from './acquisitionTypes';
import type { InstrumentTelemetry, SystemStatusResponse } from './recoveryTypes';
import type { TelemetrySyncBridge } from './useAcquisitionQueries';

export interface UseAcquisitionRealtimeOptions {
  realtime: AcquisitionRealtimeClient | null;
  selectedId: string | null;
  instrumentId: string | null;
  selectedIdRef: RefObject<string | null>;
  instrumentIdRef: RefObject<string | null>;
  acquisitionsRef: RefObject<AcquisitionRecord[]>;
  applySpectrumChunk: (evt: SpectrumChunkStagedHubEvent) => void;
  resetPreview: (acquisitionId?: string | null) => void;
  resyncAll: (preferredSelectedId?: string | null, options?: { reuseInFlight?: boolean }) => Promise<unknown>;
  telemetryBridgeRef: RefObject<TelemetrySyncBridge | null>;
  onInitialSyncCompleteRef: RefObject<(() => Promise<void>) | null>;
}

export function useAcquisitionRealtime({
  realtime,
  selectedId,
  instrumentId,
  selectedIdRef,
  instrumentIdRef,
  acquisitionsRef,
  applySpectrumChunk,
  resetPreview,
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
  const subscribedInstrumentRef = useRef<string | null>(null);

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
      const eventState = normalizeAcquisitionState(evt.state ?? evt.stateName);
      const isSelected = selectedIdRef.current === evt.acquisitionId;
      const isKnown = acquisitionsRef.current.some((a) => a.acquisitionId === evt.acquisitionId);

      if (!isKnown) {
        // Unknown acquisition (e.g. started from another entry): trigger full authoritative resync
        // so list, selection, detail, spectrum, and subscriptions all reconcile together.
        void resyncAll(selectedIdRef.current);
        return;
      }

      if (isTerminalAcquisitionState(eventState)) {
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

      applySpectrumChunk(evt);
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
      if (instrumentIdRef.current) {
        subscribedInstrumentRef.current = instrumentIdRef.current;
        void realtime.subscribeInstrument(instrumentIdRef.current);
      }
      if (selectedIdRef.current) {
        subscribedAcquisitionRef.current = selectedIdRef.current;
        void realtime.subscribeAcquisition(selectedIdRef.current);
      }
      // Drop stale pre-disconnect preview before resync so newer HTTP spectra are never shadowed.
      resetPreview(selectedIdRef.current);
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
        if (instrumentIdRef.current) {
          subscribedInstrumentRef.current = instrumentIdRef.current;
          await realtime.subscribeInstrument(instrumentIdRef.current);
        }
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
    applySpectrumChunk,
    instrumentIdRef,
    onInitialSyncCompleteRef,
    queryClient,
    realtime,
    resetPreview,
    resyncAll,
    selectedIdRef,
  ]);

  // Keep SignalR instrument group subscription aligned with authoritative instrumentId.
  useEffect(() => {
    if (!realtime) return;
    const prevId = subscribedInstrumentRef.current;
    if (prevId && prevId !== instrumentId) {
      void realtime.unsubscribeInstrument(prevId);
    }
    if (instrumentId) {
      subscribedInstrumentRef.current = instrumentId;
      void realtime.subscribeInstrument(instrumentId);
    } else {
      subscribedInstrumentRef.current = null;
    }
  }, [realtime, instrumentId]);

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
