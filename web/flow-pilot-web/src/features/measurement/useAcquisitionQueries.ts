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
} from './acquisitionTypes';
import type { SystemStatusResponse } from './recoveryTypes';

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
        instrumentIdRef.current = statusResult.value.instrumentId;
        telemetryBridgeRef.current?.onStatusSynced(statusResult.value, telemetrySeqAtStart);
      } else {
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
        setLivePreviewAcquisitionId(null);
      }

      return { ...statusSummary, items: list.items };
    },
    [api, loadAuthoritativeDetail, syncQuery, telemetryBridgeRef],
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
    activeAcquisition,
    selectedIdRef,
    instrumentIdRef,
    acquisitionsRef,
    resyncAll,
  };
}
