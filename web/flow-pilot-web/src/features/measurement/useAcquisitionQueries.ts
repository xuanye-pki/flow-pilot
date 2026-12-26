import { useCallback, useEffect, useMemo, useRef, useState, type RefObject } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import { i18n } from '../../shared/i18n';
import type { RegisteredInstrument } from '../instruments';
import type { FlowPilotApiClient } from './acquisitionApi';
import { acquisitionQueryKeys, createAcquisitionQueries } from './acquisitionQueries';
import {
  isActiveAcquisitionState,
  isTerminalAcquisitionState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type SpectrumChunkStagedHubEvent,
} from './acquisitionTypes';
import type { SystemStatusResponse } from './recoveryTypes';
import {
  materializeIndexedPreview,
  mergePreviewChunk,
  reconcilePreviewWithAuthoritative,
  type IndexedSpectrumPreview,
} from './spectrumPreviewBuffer';

const EMPTY_ACQUISITIONS: AcquisitionRecord[] = [];
const EMPTY_INSTRUMENTS: RegisteredInstrument[] = [];

export function formatAcquisitionError(err: unknown): string {
  if (err instanceof ApiError) {
    return `${err.code}: ${err.message}`;
  }
  if (err instanceof Error) {
    return err.message;
  }
  return i18n.t('measurement:console.unexpectedError');
}

export interface TelemetrySyncBridge {
  getSeq: () => number;
  onStatusSynced: (status: SystemStatusResponse | null, seqAtStart: number) => void;
}

export interface UseAcquisitionQueriesOptions {
  api: FlowPilotApiClient;
  enabled: boolean;
  telemetryBridgeRef: RefObject<TelemetrySyncBridge | null>;
}

export function useAcquisitionQueries({ api, enabled, telemetryBridgeRef }: UseAcquisitionQueriesOptions) {
  const queryClient = useQueryClient();
  const queries = useMemo(() => createAcquisitionQueries(api), [api]);

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [livePreviewAcquisitionId, setLivePreviewAcquisitionId] = useState<string | null>(null);

  const selectedIdRef = useRef<string | null>(null);
  const instrumentIdRef = useRef<string | null>(null);
  const acquisitionsRef = useRef<AcquisitionRecord[]>([]);
  const resyncGenerationRef = useRef(0);
  const previewBuffersRef = useRef<Map<string, IndexedSpectrumPreview>>(new Map());
  const statusFetchStartSeqRef = useRef(0);

  const fetchSystemStatus = useCallback(() => {
    statusFetchStartSeqRef.current = telemetryBridgeRef.current?.getSeq() ?? 0;
    return api.getSystemStatus();
  }, [api, telemetryBridgeRef]);

  const statusQuery = useQuery({
    ...queries.status(),
    queryFn: fetchSystemStatus,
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
  const statusError = statusFailed ? formatAcquisitionError(statusQuery.error) : null;
  const historyError = listQuery.isError ? formatAcquisitionError(listQuery.error) : null;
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

  useEffect(() => {
    acquisitionsRef.current = acquisitions;
  }, [acquisitions]);

  useEffect(() => {
    selectedIdRef.current = selectedId;
  }, [selectedId]);

  const resetPreview = useCallback(
    (acquisitionId?: string | null) => {
      if (acquisitionId) {
        previewBuffersRef.current.delete(acquisitionId);
        queryClient.removeQueries({ queryKey: acquisitionQueryKeys.preview(acquisitionId), exact: true });
        setLivePreviewAcquisitionId((prev) => (prev === acquisitionId ? null : prev));
        return;
      }
      previewBuffersRef.current.clear();
      queryClient.removeQueries({
        predicate: (query) => query.queryKey[0] === 'acquisition' && query.queryKey[2] === 'preview',
      });
      setLivePreviewAcquisitionId(null);
    },
    [queryClient],
  );

  const initializeLivePreview = useCallback(
    (created: AcquisitionRecord) => {
      const buffer: IndexedSpectrumPreview = {
        acquisitionId: created.acquisitionId,
        xUnit: 'nm',
        yUnit: created.resultUnit || (created.measurementMode === 'PercentTransmittance' ? '%T' : 'A'),
        pointsByIndex: new Map(),
        totalReceivedPoints: 0,
      };
      previewBuffersRef.current.set(created.acquisitionId, buffer);
      queryClient.setQueryData<AcquisitionSpectrumResult>(
        acquisitionQueryKeys.preview(created.acquisitionId),
        materializeIndexedPreview(buffer),
      );
      setLivePreviewAcquisitionId(created.acquisitionId);
    },
    [queryClient],
  );

  const applySpectrumChunk = useCallback(
    (evt: SpectrumChunkStagedHubEvent) => {
      const persistedBaseline = queryClient.getQueryData<AcquisitionSpectrumResult>(
        acquisitionQueryKeys.spectrum(evt.acquisitionId),
      );
      const selectedAcq = acquisitionsRef.current.find((a) => a.acquisitionId === evt.acquisitionId);
      const fallbackUnit = selectedAcq?.resultUnit ?? selectedAcq?.methodSnapshot.resultUnit ?? 'A';
      const { buffer, result } = mergePreviewChunk(
        previewBuffersRef.current.get(evt.acquisitionId),
        persistedBaseline,
        evt,
        fallbackUnit,
      );
      previewBuffersRef.current.set(evt.acquisitionId, buffer);
      queryClient.setQueryData<AcquisitionSpectrumResult>(
        acquisitionQueryKeys.preview(evt.acquisitionId),
        result,
      );
      setLivePreviewAcquisitionId(evt.acquisitionId);
    },
    [queryClient],
  );

  // Unified authoritative status sync across resyncAll, invalidations, and focus refetches.
  useEffect(() => {
    if (statusQuery.status === 'success' && systemStatus) {
      instrumentIdRef.current = systemStatus.instrumentId;
      telemetryBridgeRef.current?.onStatusSynced(systemStatus, statusFetchStartSeqRef.current);
    } else if (statusQuery.status === 'error') {
      instrumentIdRef.current = null;
      telemetryBridgeRef.current?.onStatusSynced(null, statusFetchStartSeqRef.current);
    }
  }, [statusQuery.dataUpdatedAt, statusQuery.errorUpdatedAt, statusQuery.status, systemStatus, telemetryBridgeRef]);

  // Unified authoritative list -> selection sync so external starts or HTTP refreshes stay aligned.
  useEffect(() => {
    if (listQuery.status !== 'success') {
      return;
    }
    const activeId = acquisitions.find((item) => isActiveAcquisitionState(item.state))?.acquisitionId ?? null;
    if (activeId && selectedIdRef.current !== activeId) {
      selectedIdRef.current = activeId;
      setSelectedId(activeId);
    } else if (!selectedIdRef.current && acquisitions.length > 0) {
      selectedIdRef.current = acquisitions[0].acquisitionId;
      setSelectedId(acquisitions[0].acquisitionId);
    } else if (acquisitions.length === 0) {
      selectedIdRef.current = null;
      setSelectedId(null);
      resetPreview();
    }
  }, [acquisitions, listQuery.dataUpdatedAt, listQuery.status, resetPreview]);

  // Reconcile preview against authoritative HTTP spectrum or clear on terminal state.
  useEffect(() => {
    if (!selectedId) {
      return;
    }
    if (selectedIsTerminal) {
      resetPreview(selectedId);
      return;
    }
    if (!persistedSpectrum || persistedSpectrum.acquisitionId !== selectedId) {
      return;
    }
    const existing = previewBuffersRef.current.get(selectedId);
    if (!existing) {
      return;
    }
    const { buffer, result } = reconcilePreviewWithAuthoritative(existing, persistedSpectrum);
    previewBuffersRef.current.set(selectedId, buffer);
    queryClient.setQueryData<AcquisitionSpectrumResult>(
      acquisitionQueryKeys.preview(selectedId),
      result,
    );
  }, [persistedSpectrum, queryClient, resetPreview, selectedId, selectedIsTerminal, spectrumQuery.dataUpdatedAt]);

  const setRegisteredInstruments = useCallback(
    (next: RegisteredInstrument[]) => {
      queryClient.setQueryData(acquisitionQueryKeys.instruments, next);
    },
    [queryClient],
  );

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
          resetPreview(acquisitionId);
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
    [queries, queryClient, resetPreview],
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
      const telemetrySeqAtStart = telemetryBridgeRef.current?.getSeq() ?? 0;
      const reuseInFlight = Boolean(options?.reuseInFlight);
      const [statusResult, listResult] = await Promise.all([
        syncQuery(acquisitionQueryKeys.status, fetchSystemStatus, reuseInFlight),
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
        // Update ref synchronously so startup IIFE sees instrumentId before React commits effects.
        instrumentIdRef.current = statusResult.value.instrumentId;
        telemetryBridgeRef.current?.onStatusSynced(statusResult.value, telemetrySeqAtStart);
      } else {
        instrumentIdRef.current = null;
        telemetryBridgeRef.current?.onStatusSynced(null, telemetrySeqAtStart);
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
        selectedIdRef.current = null;
        setSelectedId(null);
        resetPreview();
      }

      return { ...statusSummary, items: list.items };
    },
    [api, fetchSystemStatus, loadAuthoritativeDetail, resetPreview, syncQuery, telemetryBridgeRef],
  );

  const activeAcquisition = useMemo(
    () => acquisitions.find((a) => isActiveAcquisitionState(a.state)) ?? null,
    [acquisitions],
  );

  return {
    serverReachable,
    systemStatus,
    statusError,
    registeredInstruments,
    setRegisteredInstruments,
    acquisitions,
    totalCount,
    historyError,
    selectedId,
    setSelectedId,
    selectedDetail,
    spectrum,
    artifactInfo,
    isLivePreview,
    setLivePreviewAcquisitionId,
    applySpectrumChunk,
    resetPreview,
    initializeLivePreview,
    activeAcquisition,
    instrumentId: systemStatus?.instrumentId ?? null,
    selectedIdRef,
    instrumentIdRef,
    acquisitionsRef,
    resyncAll,
  };
}
