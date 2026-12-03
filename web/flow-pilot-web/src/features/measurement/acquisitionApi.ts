import { createJsonRequester, parseErrorResponse } from '../../infrastructure/http/jsonRequest';
import { createInstrumentApiClient, type InstrumentApiClient } from '../instruments/instrumentApi';
import {
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionListResult,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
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
  listAcquisitions(limit?: number, offset?: number): Promise<AcquisitionListResult>;
  getAcquisition(id: string): Promise<AcquisitionRecord>;
  getSpectrum(id: string): Promise<AcquisitionSpectrumResult>;
  getArtifactInfo(id: string): Promise<ArtifactInfo | null>;
  startAcquisition(payload: StartAcquisitionPayload): Promise<AcquisitionRecord>;
  stopAcquisition(id: string, reason?: string): Promise<void>;
  rebuildInstrumentSession(payload?: RebuildInstrumentSessionPayload): Promise<RebuildInstrumentSessionResult>;
}

interface RawAcquisitionRecord extends Omit<AcquisitionRecord, 'state' | 'coverageState'> {
  state: number | string;
  coverageState: number | string;
}

interface RawAcquisitionListResult {
  items: RawAcquisitionRecord[];
  totalCount: number;
}

function mapAcquisitionRecord(raw: RawAcquisitionRecord): AcquisitionRecord {
  return {
    ...raw,
    state: normalizeAcquisitionState(raw.state),
    coverageState: normalizeCoverageState(raw.coverageState),
  };
}

export function createHttpApiClient(fetchImpl: typeof fetch = fetch): FlowPilotApiClient {
  const requestJson = createJsonRequester(fetchImpl);
  return {
    instruments: createInstrumentApiClient(fetchImpl),
    async getSystemStatus(instrumentId?: string): Promise<SystemStatusResponse> {
      const qs = instrumentId ? `?instrumentId=${encodeURIComponent(instrumentId)}` : '';
      return requestJson<SystemStatusResponse>(`/api/system/status${qs}`);
    },

    async confirmRecovery(payload: ConfirmRecoveryPayload): Promise<void> {
      await requestJson<unknown>('/api/system/confirm-recovery', {
        method: 'POST',
        body: JSON.stringify(payload),
      });
    },

    async listAcquisitions(limit = 50, offset = 0): Promise<AcquisitionListResult> {
      const raw = await requestJson<RawAcquisitionListResult>(
        `/api/acquisitions?limit=${encodeURIComponent(limit)}&offset=${encodeURIComponent(offset)}`,
      );
      return {
        totalCount: raw.totalCount,
        items: raw.items.map(mapAcquisitionRecord),
      };
    },

    async getAcquisition(id: string): Promise<AcquisitionRecord> {
      const raw = await requestJson<RawAcquisitionRecord>(`/api/acquisitions/${encodeURIComponent(id)}`);
      return mapAcquisitionRecord(raw);
    },

    async getSpectrum(id: string): Promise<AcquisitionSpectrumResult> {
      return requestJson<AcquisitionSpectrumResult>(`/api/acquisitions/${encodeURIComponent(id)}/spectrum`);
    },

    async getArtifactInfo(id: string): Promise<ArtifactInfo | null> {
      const response = await fetchImpl(`/api/acquisitions/${encodeURIComponent(id)}/artifact-info`, {
        cache: 'no-store',
      });
      if (response.status === 404) {
        return null;
      }
      if (!response.ok) {
        throw await parseErrorResponse(response);
      }
      return (await response.json()) as ArtifactInfo;
    },

    async startAcquisition(payload: StartAcquisitionPayload): Promise<AcquisitionRecord> {
      const raw = await requestJson<RawAcquisitionRecord>('/api/acquisitions', {
        method: 'POST',
        body: JSON.stringify(payload),
      });
      return mapAcquisitionRecord(raw);
    },

    async stopAcquisition(id: string, reason?: string): Promise<void> {
      await requestJson<unknown>(`/api/acquisitions/${encodeURIComponent(id)}/stop`, {
        method: 'POST',
        body: JSON.stringify({ reason: reason ?? 'Operator requested stop from Web Console' }),
      });
    },

    async rebuildInstrumentSession(
      payload?: RebuildInstrumentSessionPayload,
    ): Promise<RebuildInstrumentSessionResult> {
      return requestJson<RebuildInstrumentSessionResult>('/api/system/rebuild-instrument-session', {
        method: 'POST',
        body: JSON.stringify(payload ?? {}),
      });
    },
  };
}
