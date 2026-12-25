import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { SignalRConnectionState } from '../../infrastructure/realtime/signalRConnection';
import { i18n } from '../../shared/i18n';
import type { RegisteredInstrument } from '../instruments/instrumentApi';
import { createHttpApiClient, type FlowPilotApiClient } from './acquisitionApi';
import { acquisitionQueryKeys, createAcquisitionQueries } from './acquisitionQueries';
import {
  createSignalRRealtimeClient,
  type AcquisitionRealtimeClient,
} from './acquisitionRealtime';
import {
  isActiveAcquisitionState,
  isTerminalAcquisitionState,
  normalizeAcquisitionState,
  type AcquisitionListResult,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type StartAcquisitionPayload,
} from './acquisitionTypes';
import type { ConfirmRecoveryPayload, InstrumentTelemetry, SystemStatusResponse } from './recoveryTypes';

const EMPTY_ACQUISITIONS: AcquisitionRecord[] = [];
const EMPTY_INSTRUMENTS: RegisteredInstrument[] = [];

export interface AcquisitionClients {
  apiClient?: FlowPilotApiClient;
  realtimeClient?: AcquisitionRealtimeClient;
}

export interface PendingScanSubmission {
  idempotencyKey: string;
  payload: StartAcquisitionPayload;
  lastLookupStatus: 'checking' | 'not-found' | 'error';
}

export const PENDING_SCAN_STORAGE_KEY = 'flow-pilot-pending-scan-v1';

function readPersistedPendingScan(): PendingScanSubmission | null {
  try {
    if (typeof window === 'undefined' || typeof window.sessionStorage === 'undefined') {
      return null;
    }
    const raw = window.sessionStorage.getItem(PENDING_SCAN_STORAGE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as Partial<PendingScanSubmission> | null;
    if (
      !parsed ||
      typeof parsed.idempotencyKey !== 'string' ||
      parsed.idempotencyKey.length === 0 ||
      !parsed.payload ||
      typeof parsed.payload !== 'object' ||
      typeof parsed.payload.startWavelengthNm !== 'number' ||
      !Number.isFinite(parsed.payload.startWavelengthNm) ||
      typeof parsed.payload.endWavelengthNm !== 'number' ||
      !Number.isFinite(parsed.payload.endWavelengthNm) ||
      typeof parsed.payload.intervalNm !== 'number' ||
      !Number.isFinite(parsed.payload.intervalNm)
    ) {
      return null;
    }
    const status =
      parsed.lastLookupStatus === 'checking' ||
      parsed.lastLookupStatus === 'not-found' ||
      parsed.lastLookupStatus === 'error'
        ? parsed.lastLookupStatus
        : 'not-found';
    return {
      idempotencyKey: parsed.idempotencyKey,
      payload: parsed.payload,
      lastLookupStatus: status,
    };
  } catch {
    return null;
  }
}

function writePersistedPendingScan(pending: PendingScanSubmission | null): void {
  try {
    if (typeof window === 'undefined' || typeof window.sessionStorage === 'undefined') {
      return;
    }
    if (pending === null) {
      window.sessionStorage.removeItem(PENDING_SCAN_STORAGE_KEY);
    } else {
      window.sessionStorage.setItem(PENDING_SCAN_STORAGE_KEY, JSON.stringify(pending));
    }
  } catch {
    // Ignore storage quota or sandbox restrictions; in-memory state remains active.
  }
}

function formatError(err: unknown): string {
  if (err instanceof ApiError) {
    return `${err.code}: ${err.message}`;
  }
  if (err instanceof Error) {
    return err.message;
  }
  return i18n.t('measurement:console.unexpectedError');
}

export function useAcquisitionConsole({ apiClient: injectedApi, realtimeClient: injectedRealtime }: AcquisitionClients = {},
  { enabled = true } = {},
) {
  const queryClient = useQueryClient();
  const api = useMemo(() => injectedApi ?? createHttpApiClient(), [injectedApi]);
  const queries = useMemo(() => createAcquisitionQueries(api), [api]);
  const realtime = useMemo(
    () => enabled ? injectedRealtime ?? createSignalRRealtimeClient() : null,
    [enabled, injectedRealtime],
  );

  const [realtimeState, setRealtimeState] = useState<SignalRConnectionState>('connecting');
  const [instrumentTelemetry, setInstrumentTelemetry] = useState<InstrumentTelemetry | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [livePreviewAcquisitionId, setLivePreviewAcquisitionId] = useState<string | null>(null);

  const statusQuery = useQuery({
    ...queries.status(),
    enabled,
  });
  const listQuery = useQuery({
    ...queries.list(),
    enabled,
  });
  const instrumentsQuery = useQuery({
    queryKey: acquisitionQueryKeys.instruments,
    queryFn: () => api.instruments!.list(),
    enabled: enabled && Boolean(api.instruments),
    retry: false,
  });
  const detailQuery = useQuery({
    ...queries.detail(selectedId ?? ''),
    enabled: enabled && Boolean(selectedId),
    retry: false,
  });
  const spectrumQuery = useQuery({
    ...queries.spectrum(selectedId ?? ''),
    enabled: enabled && Boolean(selectedId),
    retry: false,
  });
  const activeDetailForArtifact =
    selectedId && detailQuery.data?.acquisitionId === selectedId ? detailQuery.data : null;
  const artifactQuery = useQuery({
    ...queries.artifact(selectedId ?? '', activeDetailForArtifact?.artifactId),
    enabled: enabled && Boolean(selectedId) && Boolean(activeDetailForArtifact?.artifactId),
    retry: false,
  });
  // Live spectrum preview increments live in a dedicated cache entry decoupled from persisted HTTP spectrum reads.
  const previewQuery = useQuery<AcquisitionSpectrumResult | null>({
    queryKey: acquisitionQueryKeys.preview(selectedId ?? ''),
    queryFn: async () => null,
    enabled: false,
    staleTime: Infinity,
  });

  const statusFailed = statusQuery.isError;
  const systemStatus: SystemStatusResponse | null = statusFailed ? null : (statusQuery.data ?? null);
  const serverReachable = statusFailed ? statusQuery.error instanceof ApiError : true;
  const statusError = statusFailed ? formatError(statusQuery.error) : null;
  const historyError = listQuery.isError ? formatError(listQuery.error) : null;
  const acquisitions = listQuery.data?.items ?? EMPTY_ACQUISITIONS;
  const totalCount = listQuery.data?.totalCount ?? 0;
  const registeredInstruments = instrumentsQuery.data ?? EMPTY_INSTRUMENTS;

  const selectedDetail = activeDetailForArtifact;
  const persistedSpectrum =
    selectedId && spectrumQuery.data?.acquisitionId === selectedId ? spectrumQuery.data : null;
  const previewSpectrum =
    selectedId && previewQuery.data?.acquisitionId === selectedId ? previewQuery.data : null;
  const selectedIsTerminal = Boolean(selectedDetail && isTerminalAcquisitionState(selectedDetail.state));
  const isLivePreview = Boolean(selectedId && livePreviewAcquisitionId === selectedId && !selectedIsTerminal);
  const spectrum = isLivePreview ? (previewSpectrum ?? persistedSpectrum) : persistedSpectrum;
  const artifactInfo =
    selectedId && selectedDetail?.artifactId && artifactQuery.data?.artifactId === selectedDetail.artifactId
      ? artifactQuery.data
      : null;

  const setRegisteredInstruments = useCallback(
    (next: RegisteredInstrument[]) => {
      queryClient.setQueryData(acquisitionQueryKeys.instruments, next);
    },
    [queryClient],
  );

  const [confirming, setConfirming] = useState(false);
  const [confirmError, setConfirmError] = useState<string | null>(null);
  const [rebuilding, setRebuilding] = useState(false);
  const [rebuildError, setRebuildError] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);
  const [stopping, setStopping] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [actionNotice, setActionNotice] = useState<string | null>(null);
  const [pendingUnknownScan, setPendingUnknownScan] = useState<PendingScanSubmission | null>(() =>
    enabled ? readPersistedPendingScan() : null,
  );
  const [reconcilingPendingScan, setReconcilingPendingScan] = useState(false);

  const selectedIdRef = useRef<string | null>(null);
  const instrumentIdRef = useRef<string>('inst-phoenix-1');
  const telemetryInstrumentIdRef = useRef<string | null>(null);
  const telemetryObservedAtMsRef = useRef<number | null>(null);
  const telemetryEventSeqRef = useRef(0);
  const resyncGenerationRef = useRef(0);
  const subscribedAcquisitionRef = useRef<string | null>(null);
  const acquisitionsRef = useRef<AcquisitionRecord[]>([]);
  const pendingUnknownScanRef = useRef<PendingScanSubmission | null>(pendingUnknownScan);
  const mountedRef = useRef(true);
  const startingRef = useRef(false);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const updatePendingUnknownScan = useCallback(
    (next: PendingScanSubmission | null) => {
      pendingUnknownScanRef.current = next;
      setPendingUnknownScan(next);
      if (enabled) {
        writePersistedPendingScan(next);
      }
    },
    [enabled],
  );

  useEffect(() => {
    acquisitionsRef.current = acquisitions;
  }, [acquisitions]);

  useEffect(() => {
    selectedIdRef.current = selectedId;
  }, [selectedId]);

  const loadAuthoritativeDetail = useCallback(
    async (acquisitionId: string, options?: { reuseInFlight?: boolean }) => {
      try {
        if (options?.reuseInFlight) {
          await Promise.all([
            queryClient.fetchQuery({ ...queries.detail(acquisitionId), staleTime: Infinity, retry: false }),
            queryClient.fetchQuery({ ...queries.spectrum(acquisitionId), staleTime: Infinity, retry: false }),
          ]);
        } else {
          await Promise.all([
            queryClient.refetchQueries({ queryKey: acquisitionQueryKeys.detail(acquisitionId), exact: true }, { cancelRefetch: true }),
            queryClient.refetchQueries({ queryKey: acquisitionQueryKeys.spectrum(acquisitionId), exact: true }, { cancelRefetch: true }),
          ]);
        }

        if (selectedIdRef.current !== acquisitionId) {
          return;
        }

        const detail = queryClient.getQueryData<AcquisitionRecord>(acquisitionQueryKeys.detail(acquisitionId));
        if (detail && !isActiveAcquisitionState(detail.state)) {
          setLivePreviewAcquisitionId((prev) => (prev === acquisitionId ? null : prev));
        }

        if (detail?.artifactId) {
          const artifactKey = acquisitionQueryKeys.artifact(acquisitionId, detail.artifactId);
          if (options?.reuseInFlight) {
            await queryClient.fetchQuery({ ...queries.artifact(acquisitionId, detail.artifactId), staleTime: Infinity, retry: false });
          } else {
            const state = queryClient.getQueryState(artifactKey);
            if (state) {
              await queryClient.refetchQueries({ queryKey: artifactKey, exact: true }, { cancelRefetch: true });
            } else {
              await queryClient.fetchQuery({ ...queries.artifact(acquisitionId, detail.artifactId), staleTime: 0, retry: false });
            }
          }
        }
      } catch {
        // Keep previous state; next resync will reconcile.
      }
    },
    [queries, queryClient],
  );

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

  const syncQuery = useCallback(
    async <T,>(
      queryKey: readonly unknown[],
      queryFn: () => Promise<T>,
      reuseInFlight: boolean,
    ): Promise<{ status: 'fulfilled'; value: T } | { status: 'rejected'; reason: unknown }> => {
      if (reuseInFlight) {
        const existing = queryClient.getQueryState<T>(queryKey);
        if (existing?.status === 'error') {
          return { status: 'rejected', reason: existing.error };
        }
        try {
          const value = await queryClient.fetchQuery({
            queryKey,
            queryFn,
            staleTime: Infinity,
            retry: false,
          });
          return { status: 'fulfilled', value };
        } catch (reason) {
          return { status: 'rejected', reason };
        }
      }

      await queryClient.refetchQueries({ queryKey, exact: true }, { cancelRefetch: true });
      const state = queryClient.getQueryState<T>(queryKey);
      if (state?.status === 'error') {
        return { status: 'rejected', reason: state.error };
      }
      if (state?.data !== undefined) {
        return { status: 'fulfilled', value: state.data };
      }
      try {
        const value = await queryClient.fetchQuery({
          queryKey,
          queryFn,
          staleTime: 0,
          retry: false,
        });
        return { status: 'fulfilled', value };
      } catch (reason) {
        return { status: 'rejected', reason };
      }
    },
    [queryClient],
  );

  // Authoritative Resync Invariant:
  // Called on initial mount, browser refresh, SignalR reconnect, confirmation, and manual resync.
  const resyncAll = useCallback(
    async (preferredSelectedId?: string | null, options?: { reuseInFlight?: boolean }) => {
      const generation = ++resyncGenerationRef.current;
      const telemetrySeqAtStart = telemetryEventSeqRef.current;
      const reuseInFlight = Boolean(options?.reuseInFlight);
      const [statusResult, listResult] = await Promise.all([
        syncQuery(acquisitionQueryKeys.status, () => api.getSystemStatus(), reuseInFlight),
        syncQuery(acquisitionQueryKeys.list, () => api.listAcquisitions(50, 0), reuseInFlight),
      ]);
      const statusSummary =
        statusResult.status === 'fulfilled'
          ? {
              statusReachable: true,
              canAcceptNewWork: statusResult.value.canAcceptNewWork,
              hasUnknownOperation: statusResult.value.serverPermit.hasUnknownOperation,
            }
          : {
              statusReachable: false,
              canAcceptNewWork: false,
              hasUnknownOperation: false,
            };

      if (generation !== resyncGenerationRef.current) {
        return { ...statusSummary, items: acquisitionsRef.current };
      }

      if (statusResult.status === 'fulfilled') {
        const nextInstrumentId = statusResult.value.instrumentId;
        const instrumentChanged =
          telemetryInstrumentIdRef.current !== null &&
          telemetryInstrumentIdRef.current !== nextInstrumentId;
        instrumentIdRef.current = nextInstrumentId;
        const connected = statusResult.value.deviceHostReadiness.instrumentLinkState === 'CONNECTED';
        if (instrumentChanged) {
          telemetryInstrumentIdRef.current = nextInstrumentId;
          telemetryObservedAtMsRef.current = null;
          setInstrumentTelemetry(null);
          applyInstrumentTelemetry(
            nextInstrumentId,
            connected ? (statusResult.value.telemetry ?? null) : null,
            { forceClearOnNull: true },
          );
        } else if (telemetryEventSeqRef.current === telemetrySeqAtStart) {
          applyInstrumentTelemetry(
            nextInstrumentId,
            connected ? (statusResult.value.telemetry ?? null) : null,
            { forceClearOnNull: true },
          );
        }
      } else {
        applyInstrumentTelemetry(null, null, { forceClearOnNull: true });
      }

      if (listResult.status === 'rejected') {
        return { ...statusSummary, items: acquisitionsRef.current };
      }

      const list = listResult.value;
      acquisitionsRef.current = list.items;

      const activeId = list.items.find((item) => isActiveAcquisitionState(item.state))?.acquisitionId;
      const targetId =
        activeId ??
        preferredSelectedId ??
        selectedIdRef.current ??
        (list.items.length > 0 ? list.items[0].acquisitionId : null);

      if (targetId) {
        const prevSelectedId = selectedIdRef.current;
        selectedIdRef.current = targetId;
        setSelectedId(targetId);
        // Only refetch directly when targetId was already mounted; changing selectedId triggers useQuery mount fetches.
        if (targetId === prevSelectedId || !reuseInFlight) {
          await loadAuthoritativeDetail(targetId, { reuseInFlight: targetId !== prevSelectedId || reuseInFlight });
        }
      } else {
        setLivePreviewAcquisitionId(null);
      }

      return { ...statusSummary, items: list.items };
    },
    [api, applyInstrumentTelemetry, loadAuthoritativeDetail, syncQuery],
  );

  // Initial authoritative load + SignalR WebSocket lifecycle.
  useEffect(() => {
    if (!realtime) return;
    let disposed = false;

    const unsubAcq = realtime.onAcquisitionUpdated((evt) => {
      const nextState = normalizeAcquisitionState(evt.stateName ?? evt.state);
      const isSelected = selectedIdRef.current === evt.acquisitionId;

      if (isTerminalAcquisitionState(nextState)) {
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
      if (!disposed && pendingUnknownScanRef.current !== null) {
        await reconcilePendingScan(pendingUnknownScanRef.current);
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
  // reconcilePendingScan is invoked only for persisted pending scans on initial mount.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, applyInstrumentTelemetry, queryClient, realtime, resyncAll]);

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

  const applyStartOutcome = useCallback(
    async (created: AcquisitionRecord) => {
      updatePendingUnknownScan(null);
      selectedIdRef.current = created.acquisitionId;
      setSelectedId(created.acquisitionId);

      const known = acquisitionsRef.current.find((item) => item.acquisitionId === created.acquisitionId);
      if (known || !isActiveAcquisitionState(created.state)) {
        const resync = await resyncAll(created.acquisitionId);
        const latest = resync.items.find((item) => item.acquisitionId === created.acquisitionId) ?? known ?? created;
        if (isActiveAcquisitionState(latest.state)) {
          await realtime?.subscribeAcquisition(latest.acquisitionId);
        }
        setActionNotice(i18n.t('measurement:console.locatedExisting', { shortId: latest.acquisitionId.slice(0, 8), state: latest.state }));
        return;
      }

      queryClient.setQueryData<AcquisitionListResult>(acquisitionQueryKeys.list, (prev) => {
        const items = prev?.items ?? [];
        const idx = items.findIndex((item) => item.acquisitionId === created.acquisitionId);
        if (idx !== -1) {
          if (created.version < items[idx].version) {
            return prev;
          }
          const copy = [...items];
          copy[idx] = created;
          return { items: copy, totalCount: prev?.totalCount ?? copy.length };
        }
        return { items: [created, ...items], totalCount: (prev?.totalCount ?? items.length) + 1 };
      });
      queryClient.setQueryData<AcquisitionRecord>(
        acquisitionQueryKeys.detail(created.acquisitionId),
        (prev) => (prev && created.version < prev.version ? prev : created),
      );
      queryClient.setQueryData<AcquisitionSpectrumResult>(
        acquisitionQueryKeys.preview(created.acquisitionId),
        {
          acquisitionId: created.acquisitionId,
          artifactId: null,
          isPartial: true,
          pointCount: 0,
          xUnit: 'nm',
          yUnit: created.resultUnit || (created.measurementMode === 'PercentTransmittance' ? '%T' : 'A'),
          points: [],
        },
      );
      setLivePreviewAcquisitionId(created.acquisitionId);
      await realtime?.subscribeAcquisition(created.acquisitionId);
      setActionNotice(i18n.t('measurement:console.scanAccepted', { shortId: created.acquisitionId.slice(0, 8) }));
    },
    [queryClient, realtime, resyncAll, updatePendingUnknownScan],
  );

  const reconcilePendingScan = useCallback(
    async (candidate?: PendingScanSubmission): Promise<'resolved' | 'still-pending'> => {
      const target = candidate ?? pendingUnknownScanRef.current;
      if (!target) return 'resolved';

      setReconcilingPendingScan(true);
      try {
        if (!api.getAcquisitionByIdempotencyKey) {
          await resyncAll(selectedIdRef.current);
          setActionError(i18n.t('measurement:console.reconcileUnsupported', { shortId: target.idempotencyKey.slice(0, 8) }));
          return 'still-pending';
        }

        const existing = await api.getAcquisitionByIdempotencyKey(target.idempotencyKey);
        if (existing !== null) {
          updatePendingUnknownScan(null);
          setActionError(null);
          selectedIdRef.current = existing.acquisitionId;
          setSelectedId(existing.acquisitionId);
          const resync = await resyncAll(existing.acquisitionId);
          const listed = resync.items.find((item) => item.acquisitionId === existing.acquisitionId);
          const latest = listed && listed.version >= existing.version ? listed : existing;
          if (isActiveAcquisitionState(latest.state)) {
            await realtime?.subscribeAcquisition(latest.acquisitionId);
          }
          setActionNotice(i18n.t('measurement:console.reconcileFound', { shortId: latest.acquisitionId.slice(0, 8), state: latest.state }));
          return 'resolved';
        }

        await resyncAll(selectedIdRef.current);
        updatePendingUnknownScan({ ...target, lastLookupStatus: 'not-found' });
        setActionError(i18n.t('measurement:console.reconcileNotFound', { shortId: target.idempotencyKey.slice(0, 8) }));
        return 'still-pending';
      } catch (err) {
        updatePendingUnknownScan({ ...target, lastLookupStatus: 'error' });
        setActionError(i18n.t('measurement:console.reconcileError', { shortId: target.idempotencyKey.slice(0, 8), error: formatError(err) }));
        await resyncAll(selectedIdRef.current);
        return 'still-pending';
      } finally {
        setReconcilingPendingScan(false);
      }
    },
    [api, realtime, resyncAll, updatePendingUnknownScan],
  );

  async function handleStartScan(
    payload: StartAcquisitionPayload,
  ): Promise<'accepted' | 'rejected' | 'reconciled' | 'unknown'> {
    if (pendingUnknownScanRef.current !== null || startingRef.current) {
      return 'unknown';
    }

    const key =
      payload.idempotencyKey && payload.idempotencyKey.trim().length > 0
        ? payload.idempotencyKey
        : typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
          ? crypto.randomUUID()
          : `scan-${Date.now()}-${Math.random().toString(16).slice(2)}`;
    const fixedPayload: StartAcquisitionPayload = {
      ...payload,
      idempotencyKey: key,
    };
    const pending: PendingScanSubmission = {
      idempotencyKey: key,
      payload: fixedPayload,
      lastLookupStatus: 'checking',
    };

    startingRef.current = true;
    if (enabled) {
      writePersistedPendingScan(pending);
    }

    setStarting(true);
    setActionError(null);
    setActionNotice(null);
    try {
      const created = await api.startAcquisition(fixedPayload);
      if (!mountedRef.current) {
        return 'accepted';
      }
      await applyStartOutcome(created);
      return 'accepted';
    } catch (err) {
      if (!mountedRef.current) {
        return 'unknown';
      }
      if (err instanceof ApiError && err.status >= 400 && err.status < 500) {
        updatePendingUnknownScan(null);
        setActionError(formatError(err));
        if (err.code === 'CurrentInstrumentChanged') {
          await resyncAll(selectedIdRef.current);
        }
        return 'rejected';
      }

      updatePendingUnknownScan(pending);
      setActionError(i18n.t('measurement:console.submitUnknown', { error: formatError(err) }));
      const outcome = await reconcilePendingScan(pending);
      return outcome === 'resolved' ? 'reconciled' : 'unknown';
    } finally {
      startingRef.current = false;
      if (mountedRef.current) {
        setStarting(false);
      }
    }
  }

  async function handleRetryPendingScan() {
    const target = pendingUnknownScanRef.current;
    if (!target) return;

    setStarting(true);
    setActionError(null);
    setActionNotice(null);
    try {
      const created = await api.startAcquisition(target.payload);
      await applyStartOutcome(created);
    } catch (err) {
      if (err instanceof ApiError && err.status === 400 && err.code === 'InvalidParameters') {
        updatePendingUnknownScan(null);
        setActionError(formatError(err));
        return;
      }

      const retryError = formatError(err);
      const outcome = await reconcilePendingScan(target);
      if (outcome === 'still-pending') {
        setActionError(i18n.t('measurement:console.retryStillPending', { error: retryError, shortId: target.idempotencyKey.slice(0, 8) }));
      }
    } finally {
      setStarting(false);
    }
  }

  async function handleStopScan(acquisitionId: string) {
    setStopping(true);
    setActionError(null);
    try {
      await api.stopAcquisition(acquisitionId, 'Operator clicked Stop in Workbench');
      setActionNotice(i18n.t('measurement:console.stopRequested'));
    } catch (err) {
      setActionError(formatError(err));
    } finally {
      setStopping(false);
    }
  }

  return {
    api, serverReachable, realtimeState, systemStatus, instrumentTelemetry, statusError, registeredInstruments, setRegisteredInstruments,
    acquisitions, totalCount, historyError, selectedDetail, spectrum, artifactInfo, isLivePreview,
    activeAcquisition, starting, stopping, actionError, actionNotice, pendingUnknownScan, reconcilingPendingScan,
    confirming, confirmError, rebuilding, rebuildError,
    handleConfirmRecovery, handleRebuildInstrumentSession, handleStartScan,
    handleReconcilePendingScan: async () => {
      await reconcilePendingScan();
    },
    handleRetryPendingScan,
    handleStopScan,
    resync: async () => {
      await resyncAll(selectedIdRef.current);
    },
  };
}
