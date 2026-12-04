import { requireData } from '../../infrastructure/http/apiError';
import { createApiClient, type ApiHttpClient } from '../../infrastructure/http/client';
import type { components } from '../../infrastructure/http/generated/schema';

export type RegisteredInstrument = components['schemas']['RegisteredInstrument'];
export type WorkstationInstrumentSelection = components['schemas']['WorkstationInstrumentSelection'];
export type RegisterInstrumentPayload = components['schemas']['RegisterInstrument'];
export type UpdateInstrumentPayload = components['schemas']['UpdateInstrument'];

export function createInstrumentApiClient(clientOrFetch?: ApiHttpClient | typeof fetch) {
  const http =
    typeof clientOrFetch === 'function'
      ? createApiClient({ fetchImpl: clientOrFetch })
      : (clientOrFetch ?? createApiClient());

  return {
    list: async (): Promise<RegisteredInstrument[]> => {
      const { data } = await http.GET('/api/instruments');
      return requireData(data);
    },
    select: async (instrumentId: string | null): Promise<WorkstationInstrumentSelection> => {
      if (instrumentId === null) {
        const { data } = await http.DELETE('/api/instruments/selection');
        return requireData(data);
      }
      const { data } = await http.PUT('/api/instruments/selection', {
        body: { instrumentId },
      });
      return requireData(data);
    },
    register: async (details: RegisterInstrumentPayload): Promise<RegisteredInstrument> => {
      const { data } = await http.POST('/api/instruments', { body: details });
      return requireData(data);
    },
    update: async (id: string, details: UpdateInstrumentPayload): Promise<RegisteredInstrument> => {
      const { data } = await http.PUT('/api/instruments/{instrumentId}', {
        params: { path: { instrumentId: id } },
        body: details,
      });
      return requireData(data);
    },
  };
}

export type InstrumentApiClient = ReturnType<typeof createInstrumentApiClient>;
