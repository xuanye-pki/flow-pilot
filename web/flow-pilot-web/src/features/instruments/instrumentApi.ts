import { createJsonRequester } from '../../infrastructure/http/jsonRequest';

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

export interface WorkstationInstrumentSelection {
  activeInstrumentId: string | null;
  lastInstrumentId: string | null;
}

interface InstrumentDetails {
  displayName: string;
  host?: string;
  port?: number;
  isEnabled?: boolean;
}

export function createInstrumentApiClient(fetchImpl: typeof fetch) {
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

export type InstrumentApiClient = ReturnType<typeof createInstrumentApiClient>;
