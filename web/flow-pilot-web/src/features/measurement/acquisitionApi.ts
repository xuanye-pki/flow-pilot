import { ApiError, requireData } from '../../infrastructure/http/apiError';
import {
  createApiClient,
  DEVICE_CONTROL_TIMEOUT_MS,
  type ApiHttpClient,
} from '../../infrastructure/http/client';
import { createInstrumentApiClient, type InstrumentApiClient } from '../instruments/instrumentApi';
import {
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionListResult,
  type AcquisitionMethodCheckResult,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
  type RawAcquisitionRecord,
  type StartAcquisitionPayload,
} from './acquisitionTypes';
import type {
  ConfirmRecoveryPayload,
  RebuildInstrumentSessionPayload,
  RebuildInstrumentSessionResult,
  SystemStatusResponse,
} from './recoveryTypes';

export interface FlowPilotApiClient {
  instruments?: InstrumentApiClient;
  getSystemStatus(instrumentId?: string): Promise<SystemStatusResponse>;
  confirmRecovery(payload: ConfirmRecoveryPayload): Promise<void>;
  listAcquisitions(limit?: number, offset?: number, signal?: AbortSignal): Promise<AcquisitionListResult>;
  getAcquisition(id: string): Promise<AcquisitionRecord>;
  getAcquisitionByIdempotencyKey?(idempotencyKey: string): Promise<AcquisitionRecord | null>;
  getSpectrum(id: string): Promise<AcquisitionSpectrumResult>;
  getArtifactInfo(id: string, signal?: AbortSignal): Promise<ArtifactInfo | null>;
  startAcquisition(payload: StartAcquisitionPayload): Promise<AcquisitionRecord>;
  checkMethodRevision?(methodRevisionId: string, instrumentId?: string): Promise<AcquisitionMethodCheckResult>;
  stopAcquisition(id: string, reason?: string): Promise<void>;
  rebuildInstrumentSession(payload?: RebuildInstrumentSessionPayload): Promise<RebuildInstrumentSessionResult>;
}

function mapAcquisitionRecord(raw: RawAcquisitionRecord): AcquisitionRecord {
  return {
    ...raw,
    state: normalizeAcquisitionState(raw.state),
    coverageState: normalizeCoverageState(raw.coverageState),
  };
}

export function createHttpApiClient(clientOrFetch?: ApiHttpClient | typeof fetch): FlowPilotApiClient {
  const http =
    typeof clientOrFetch === 'function'
      ? createApiClient({ fetchImpl: clientOrFetch })
      : (clientOrFetch ?? createApiClient());

  return {
    instruments: createInstrumentApiClient(http),
    async getSystemStatus(instrumentId?: string): Promise<SystemStatusResponse> {
      const { data } = await http.GET(
        '/api/system/status',
        instrumentId ? { params: { query: { instrumentId } } } : undefined,
      );
      return requireData(data);
    },

    async confirmRecovery(payload: ConfirmRecoveryPayload): Promise<void> {
      await http.POST('/api/system/confirm-recovery', { body: payload });
    },

    async listAcquisitions(limit = 50, offset = 0, signal?: AbortSignal): Promise<AcquisitionListResult> {
      const { data } = await http.GET('/api/acquisitions', {
        params: { query: { limit, offset } }, ...(signal ? { signal } : {}),
      });
      const raw = requireData(data);
      return {
        totalCount: raw.totalCount,
        items: raw.items.map(mapAcquisitionRecord),
      };
    },

    async getAcquisition(id: string): Promise<AcquisitionRecord> {
      const { data } = await http.GET('/api/acquisitions/{id}', {
        params: { path: { id } },
      });
      return mapAcquisitionRecord(requireData(data));
    },

    async getAcquisitionByIdempotencyKey(idempotencyKey: string): Promise<AcquisitionRecord | null> {
      try {
        const { data } = await http.GET('/api/acquisitions/by-idempotency-key', {
          params: { query: { idempotencyKey } },
        });
        return mapAcquisitionRecord(requireData(data));
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) {
          return null;
        }
        throw err;
      }
    },

    async getSpectrum(id: string): Promise<AcquisitionSpectrumResult> {
      const { data } = await http.GET('/api/acquisitions/{id}/spectrum', {
        params: { path: { id } },
      });
      return requireData(data);
    },

    async getArtifactInfo(id: string, signal?: AbortSignal): Promise<ArtifactInfo | null> {
      try {
        const { data } = await http.GET('/api/acquisitions/{id}/artifact-info', {
          params: { path: { id } }, ...(signal ? { signal } : {}),
        });
        return requireData(data);
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) {
          return null;
        }
        throw err;
      }
    },

    async startAcquisition(payload: StartAcquisitionPayload): Promise<AcquisitionRecord> {
      const { data } = await http.POST('/api/acquisitions', { body: payload });
      return mapAcquisitionRecord(requireData(data));
    },

    async checkMethodRevision(
      methodRevisionId: string,
      instrumentId?: string,
    ): Promise<AcquisitionMethodCheckResult> {
      const { data } = await http.GET('/api/acquisitions/method-check', {
        params: {
          query: {
            methodRevisionId,
            ...(instrumentId ? { instrumentId } : {}),
          },
        },
      });
      return requireData(data);
    },

    async stopAcquisition(id: string, reason?: string): Promise<void> {
      await http.POST('/api/acquisitions/{id}/stop', {
        params: { path: { id } },
        body: { reason: reason ?? 'Operator requested stop from Web Console' },
      });
    },

    async rebuildInstrumentSession(
      payload?: RebuildInstrumentSessionPayload,
    ): Promise<RebuildInstrumentSessionResult> {
      const { data } = await http.POST('/api/system/rebuild-instrument-session', {
        body: payload ?? {},
        timeoutMs: DEVICE_CONTROL_TIMEOUT_MS,
      });
      return requireData(data);
    },
  };
}
