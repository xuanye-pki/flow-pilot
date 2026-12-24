import { ApiError, requireData } from '../../infrastructure/http/apiError';
import { DEVICE_CONTROL_TIMEOUT_MS, type ApiHttpClient } from '../../infrastructure/http/client';
import type { components } from '../../infrastructure/http/generated/schema';

export type RegisteredInstrument = components['schemas']['RegisteredInstrument'];
export type WorkstationInstrumentSelection = components['schemas']['WorkstationInstrumentSelection'];
export type RegisterInstrumentPayload = components['schemas']['RegisterInstrument'];
export type UpdateInstrumentPayload = components['schemas']['UpdateInstrument'];
export type InstrumentConnectionVerification = components['schemas']['InstrumentConnectionVerification'];
export type AutoZeroInstrumentRequest = components['schemas']['AutoZeroInstrumentHttpRequest'];
export type AutoZeroInstrumentResponse = components['schemas']['AutoZeroInstrumentHttpResponse'];

function readAutoZeroConflictResponse(error: ApiError): AutoZeroInstrumentResponse | null {
  const extensions = error.problem?.extensions;
  if (!extensions || typeof extensions.executionState !== 'string' || typeof extensions.mode !== 'string') {
    return null;
  }
  const executionState = extensions.executionState;
  const status = executionState === 'Unknown'
    ? 'Unknown'
    : executionState === 'Failed'
      ? 'Failed'
      : error.code || 'Conflict';
  return {
    operationId: typeof extensions.operationId === 'string' ? extensions.operationId : null,
    deviceCommandId: typeof extensions.deviceCommandId === 'string' ? extensions.deviceCommandId : null,
    mode: extensions.mode,
    status,
    executionState,
    detail: error.problem?.detail ?? error.message,
  };
}

export function createInstrumentApiClient(http: ApiHttpClient) {
  return {
    list: async (): Promise<RegisteredInstrument[]> => {
      const { data } = await http.GET('/api/instruments');
      return requireData(data);
    },
    select: async (instrumentId: string | null): Promise<WorkstationInstrumentSelection> => {
      if (instrumentId === null) {
        const { data } = await http.DELETE('/api/instruments/selection', {
          timeoutMs: DEVICE_CONTROL_TIMEOUT_MS,
        });
        return requireData(data);
      }
      const { data } = await http.PUT('/api/instruments/selection', {
        body: { instrumentId },
        timeoutMs: DEVICE_CONTROL_TIMEOUT_MS,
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
    testConnection: async (details: components['schemas']['InstrumentConnectionTest']): Promise<InstrumentConnectionVerification> => {
      const { data } = await http.POST('/api/instruments/test-connection', {
        body: details,
        timeoutMs: DEVICE_CONTROL_TIMEOUT_MS,
      });
      return requireData(data);
    },
    autoZero: async (details: AutoZeroInstrumentRequest = {}): Promise<AutoZeroInstrumentResponse> => {
      try {
        const { data } = await http.POST('/api/instruments/autozero', {
          body: details,
          timeoutMs: DEVICE_CONTROL_TIMEOUT_MS,
        });
        return requireData(data);
      } catch (error) {
        if (error instanceof ApiError && error.status === 409) {
          const parsed = readAutoZeroConflictResponse(error);
          if (parsed) return parsed;
        }
        throw error;
      }
    },
    setDefault: async (instrumentId: string): Promise<WorkstationInstrumentSelection> => {
      const { data } = await http.PUT('/api/instruments/{instrumentId}/default', { params: { path: { instrumentId } } });
      return requireData(data);
    },
    archive: async (instrumentId: string): Promise<void> => {
      await http.DELETE('/api/instruments/{instrumentId}', { params: { path: { instrumentId } } });
    },
  };
}

type FullInstrumentApiClient = ReturnType<typeof createInstrumentApiClient>;
export type InstrumentApiClient = Omit<FullInstrumentApiClient, 'autoZero'> & Partial<Pick<FullInstrumentApiClient, 'autoZero'>>;
