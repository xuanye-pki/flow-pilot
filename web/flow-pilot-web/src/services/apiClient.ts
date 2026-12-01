import {
  normalizeAcquisitionState,
  normalizeCoverageState,
  type AcquisitionListResult,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
  type ConfirmRecoveryPayload,
  type RebuildInstrumentSessionPayload,
  type RebuildInstrumentSessionResult,
  type StartAcquisitionPayload,
  type SystemStatusResponse,
  type WorkstationInstrumentSelection,
} from '../types/api';
import type {
  ChiantiDefinition,
  ChiantiHistoryItem,
  ChiantiRun,
  ChiantiSample,
  ChiantiVersion,
} from '../types/chiantiReplay';

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

export interface FlowPilotApiClient {
  instruments?: ReturnType<typeof createInstrumentApiClient>;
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

interface RawErrorBody {
  code?: string;
  message?: string;
  title?: string;
  detail?: string;
}

function mapAcquisitionRecord(raw: RawAcquisitionRecord): AcquisitionRecord {
  return {
    ...raw,
    state: normalizeAcquisitionState(raw.state),
    coverageState: normalizeCoverageState(raw.coverageState),
  };
}

async function parseErrorResponse(response: Response): Promise<ApiError> {
  try {
    const body = (await response.json()) as RawErrorBody;
    const code = body.code ?? body.title ?? `HTTP_${response.status}`;
    const message = body.message ?? body.detail ?? response.statusText ?? 'Request failed';
    return new ApiError(response.status, code, message);
  } catch {
    return new ApiError(response.status, `HTTP_${response.status}`, response.statusText || 'Request failed');
  }
}

function createJsonRequester(fetchImpl: typeof fetch) {
  return async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
    const response = await fetchImpl(url, {
      cache: 'no-store',
      ...init,
      headers: {
        'Content-Type': 'application/json',
        ...(init?.headers ?? {}),
      },
    });

    if (!response.ok) {
      throw await parseErrorResponse(response);
    }

    return (await response.json()) as T;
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

export interface RegisteredInstrument {
  instrumentId: string;
  displayName: string | null;
  model: string;
  serialNumber: string;
  host: string | null;
  port: number | null;
  isEnabled: boolean;
  hasConnectionDetails: boolean;
  canConnect: boolean;
}

interface InstrumentDetails {
  displayName: string;
  host?: string;
  port?: number;
  isEnabled?: boolean;
}

function createInstrumentApiClient(fetchImpl: typeof fetch) {
  const request = createJsonRequester(fetchImpl);
  const base = '/api/instruments';
  return {
    list: () => request<RegisteredInstrument[]>(base),
    select: (instrumentId: string | null) =>
      request<WorkstationInstrumentSelection>(base + '/selection', instrumentId === null
        ? { method: 'DELETE' }
        : { method: 'PUT', body: JSON.stringify({ instrumentId }) }),
    register: (details: InstrumentDetails & { model: string; serialNumber: string }) =>
      request<RegisteredInstrument>(base, { method: 'POST', body: JSON.stringify(details) }),
    update: (id: string, details: Partial<InstrumentDetails>) =>
      request<RegisteredInstrument>(base + '/' + encodeURIComponent(id), {
        method: 'PUT', body: JSON.stringify(details),
      }),
  };
}

export function createChiantiReplayApiClient(fetchImpl: typeof fetch = fetch) {
  const requestJson = createJsonRequester(fetchImpl);
  const base = '/api/chianti-replay';

  function post<T>(path: string, body: object) {
    return requestJson<T>(base + path, { method: 'POST', body: JSON.stringify(body) });
  }

  return {
    definition: () => requestJson<ChiantiDefinition>(base + '/definition'),
    publish: () => post<ChiantiVersion>('/publish', {}),
    samples: () => requestJson<ChiantiSample[]>(base + '/samples'),
    createSample: (number: string, name: string) => post<ChiantiSample>('/samples', { number, name }),
    start: (sampleId: string, versionId: string) => post<ChiantiRun>('/runs', { sampleId, versionId }),
    run: (id: string) => requestJson<ChiantiRun>(base + '/runs/' + encodeURIComponent(id)),
    confirm: (id: string, operatorName: string) =>
      post<ChiantiRun>('/runs/' + encodeURIComponent(id) + '/confirm-preparation', { operatorName }),
    results: () => requestJson<ChiantiHistoryItem[]>(base + '/results'),
    result: (id: string) => requestJson<ChiantiRun>(base + '/results/' + encodeURIComponent(id)),
  };
}
