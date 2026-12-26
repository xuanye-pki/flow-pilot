import { useQuery } from '@tanstack/react-query';
import type { InstrumentApiClient } from './instrumentApi';

export {
  createInstrumentApiClient,
  type AutoZeroInstrumentRequest,
  type AutoZeroInstrumentResponse,
  type InstrumentApiClient,
  type InstrumentConnectionVerification,
  type RegisterInstrumentPayload,
  type RegisteredInstrument,
  type UpdateInstrumentPayload,
  type WorkstationInstrumentSelection,
} from './instrumentApi';

export const instrumentQueryKeys = {
  all: ['instruments'] as const,
  list: () => ['instruments', 'list'] as const,
};

export function useInstrumentsQuery(
  api: Pick<InstrumentApiClient, 'list'> | undefined,
  options?: { enabled?: boolean },
) {
  return useQuery({
    queryKey: instrumentQueryKeys.list(),
    queryFn: () => api!.list(),
    enabled: Boolean(api) && (options?.enabled ?? true),
  });
}
