import { QueryClient } from '@tanstack/react-query';
import { ApiError, TransportError } from '../http/apiError';

export function shouldRetryQuery(failureCount: number, error: unknown): boolean {
  if (failureCount >= 2) {
    return false;
  }

  if (error instanceof ApiError) {
    return !error.retryAfter && (error.status === 502 || error.status === 503 || error.status === 504);
  }

  return error instanceof TransportError && (error.kind === 'network' || error.kind === 'timeout');
}

export function createWorkbenchQueryClient(options: { retry?: boolean } = {}): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 15_000,
        gcTime: 5 * 60_000,
        refetchOnWindowFocus: true,
        refetchOnReconnect: true,
        retry: options.retry === false ? false : shouldRetryQuery,
        retryDelay: (attempt) => Math.min(1000 * 2 ** attempt, 8000),
      },
      mutations: {
        retry: false,
        networkMode: 'always',
      },
    },
  });
}
