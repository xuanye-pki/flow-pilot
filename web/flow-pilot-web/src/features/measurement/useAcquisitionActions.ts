import { useCallback, useEffect, useRef, useState, type Dispatch, type RefObject, type SetStateAction } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import {
  readStorageJson,
  removeStorageItem,
  writeStorageJson,
} from '../../infrastructure/storage/browserStorage';
import { i18n } from '../../shared/i18n';
import type { FlowPilotApiClient } from './acquisitionApi';
import { acquisitionQueryKeys } from './acquisitionQueries';
import type { AcquisitionRealtimeClient } from './acquisitionRealtime';
import {
  isActiveAcquisitionState,
  type AcquisitionListResult,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type StartAcquisitionPayload,
} from './acquisitionTypes';
import type { ConfirmRecoveryPayload } from './recoveryTypes';
import { formatAcquisitionError } from './useAcquisitionQueries';

export interface PendingScanSubmission {
  idempotencyKey: string;
  payload: StartAcquisitionPayload;
  lastLookupStatus: 'checking' | 'not-found' | 'error';
}

export const PENDING_SCAN_STORAGE_KEY = 'flow-pilot-pending-scan-v1';

function readPersistedPendingScan(): PendingScanSubmission | null {
  const parsed = readStorageJson<Partial<PendingScanSubmission>>('session', PENDING_SCAN_STORAGE_KEY);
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
}

function writePersistedPendingScan(pending: PendingScanSubmission | null): void {
  if (pending === null) {
    removeStorageItem('session', PENDING_SCAN_STORAGE_KEY);
  } else {
    writeStorageJson('session', PENDING_SCAN_STORAGE_KEY, pending);
  }
}

export interface UseAcquisitionActionsOptions {
  api: FlowPilotApiClient;
  realtime: AcquisitionRealtimeClient | null;
  enabled: boolean;
  selectedIdRef: RefObject<string | null>;
  instrumentIdRef: RefObject<string | null>;
  acquisitionsRef: RefObject<AcquisitionRecord[]>;
  setSelectedId: Dispatch<SetStateAction<string | null>>;
  setLivePreviewAcquisitionId: Dispatch<SetStateAction<string | null>>;
  resyncAll: (preferredSelectedId?: string | null, options?: { reuseInFlight?: boolean }) => Promise<{
    statusReachable: boolean;
    canAcceptNewWork: boolean;
    hasUnknownOperation: boolean;
    items: AcquisitionRecord[];
  }>;
  onInitialSyncCompleteRef: RefObject<(() => Promise<void>) | null>;
}

export function useAcquisitionActions({
  api,
  realtime,
  enabled,
  selectedIdRef,
  instrumentIdRef,
  acquisitionsRef,
  setSelectedId,
  setLivePreviewAcquisitionId,
  resyncAll,
  onInitialSyncCompleteRef,
}: UseAcquisitionActionsOptions) {
  const queryClient = useQueryClient();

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
    [acquisitionsRef, queryClient, realtime, resyncAll, selectedIdRef, setLivePreviewAcquisitionId, setSelectedId, updatePendingUnknownScan],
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
        setActionError(i18n.t('measurement:console.reconcileError', { shortId: target.idempotencyKey.slice(0, 8), error: formatAcquisitionError(err) }));
        await resyncAll(selectedIdRef.current);
        return 'still-pending';
      } finally {
        setReconcilingPendingScan(false);
      }
    },
    [api, realtime, resyncAll, selectedIdRef, setSelectedId, updatePendingUnknownScan],
  );

  useEffect(() => {
    onInitialSyncCompleteRef.current = async () => {
      if (pendingUnknownScanRef.current !== null) {
        await reconcilePendingScan(pendingUnknownScanRef.current);
      }
    };
  }, [onInitialSyncCompleteRef, reconcilePendingScan]);

  async function handleConfirmRecovery(payload: ConfirmRecoveryPayload) {
    setConfirming(true);
    setConfirmError(null);
    try {
      await api.confirmRecovery(payload);
      await resyncAll(selectedIdRef.current);
    } catch (err) {
      setConfirmError(formatAcquisitionError(err));
    } finally {
      setConfirming(false);
    }
  }

  async function handleRebuildInstrumentSession(reason?: string) {
    setRebuilding(true);
    setRebuildError(null);
    try {
      await api.rebuildInstrumentSession({
        ...(instrumentIdRef.current ? { instrumentId: instrumentIdRef.current } : {}),
        reason,
      });
    } catch (err) {
      setRebuildError(formatAcquisitionError(err));
    } finally {
      await resyncAll(selectedIdRef.current);
      setRebuilding(false);
    }
  }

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
        setActionError(formatAcquisitionError(err));
        if (err.code === 'CurrentInstrumentChanged') {
          await resyncAll(selectedIdRef.current);
        }
        return 'rejected';
      }

      updatePendingUnknownScan(pending);
      setActionError(i18n.t('measurement:console.submitUnknown', { error: formatAcquisitionError(err) }));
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
        setActionError(formatAcquisitionError(err));
        return;
      }

      const retryError = formatAcquisitionError(err);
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
      await api.stopAcquisition(acquisitionId, i18n.t('measurement:console.stopReason'));
      setActionNotice(i18n.t('measurement:console.stopRequested'));
    } catch (err) {
      setActionError(formatAcquisitionError(err));
    } finally {
      setStopping(false);
    }
  }

  return {
    starting,
    stopping,
    actionError,
    actionNotice,
    pendingUnknownScan,
    reconcilingPendingScan,
    confirming,
    confirmError,
    rebuilding,
    rebuildError,
    handleConfirmRecovery,
    handleRebuildInstrumentSession,
    handleStartScan,
    handleReconcilePendingScan: async () => {
      await reconcilePendingScan();
    },
    handleRetryPendingScan,
    handleStopScan,
  };
}
