import createClient from 'openapi-fetch';
import type { paths } from './generated/schema';
import { createApiErrorFromResponse, ProtocolError, TransportError } from './apiError';

export const DEFAULT_JSON_TIMEOUT_MS = 15_000;

export interface ApiClientOptions {
  baseUrl?: string;
  fetchImpl?: typeof fetch;
  timeoutMs?: number;
}

function resolveApiBase(baseUrl?: string): { baseUrl: string; origin: string } {
  const fallbackOrigin =
    typeof window !== 'undefined' && /^https?:/.test(window.location.origin)
      ? window.location.origin
      : 'http://localhost';

  if (!baseUrl) {
    return { baseUrl: fallbackOrigin.replace(/\/$/, ''), origin: fallbackOrigin };
  }

  const parsed = new URL(baseUrl, fallbackOrigin);
  if (!['http:', 'https:'].includes(parsed.protocol) || parsed.username || parsed.password || parsed.search || parsed.hash) {
    throw new ProtocolError('Invalid API base URL');
  }

  return { baseUrl: parsed.href.replace(/\/$/, ''), origin: parsed.origin };
}

function hasErrorName(value: unknown, name: string): boolean {
  return typeof value === 'object' && value !== null && 'name' in value && value.name === name;
}

export function createApiClient(options: ApiClientOptions = {}) {
  const { baseUrl, origin: apiOrigin } = resolveApiBase(options.baseUrl);
  const rawFetch = options.fetchImpl ?? globalThis.fetch.bind(globalThis);
  const timeoutMs = options.timeoutMs ?? DEFAULT_JSON_TIMEOUT_MS;
  const timeoutSignals = new WeakMap<Request, AbortSignal>();

  const client = createClient<paths>({
    baseUrl,
    redirect: 'error',
    cache: 'no-store',
    fetch: (request) => {
      if (timeoutMs > 0 && typeof AbortSignal !== 'undefined' && typeof AbortSignal.timeout === 'function') {
        const timeoutSignal = AbortSignal.timeout(timeoutMs);
        timeoutSignals.set(request, timeoutSignal);
        const signal =
          typeof AbortSignal.any === 'function'
            ? AbortSignal.any([request.signal, timeoutSignal])
            : timeoutSignal;
        return rawFetch(request, { signal });
      }
      return rawFetch(request);
    },
  });

  client.use({
    onRequest({ request }) {
      const targetOrigin = new URL(request.url, apiOrigin).origin;
      if (targetOrigin !== apiOrigin) {
        throw new ProtocolError('Unexpected API origin');
      }
      return request;
    },
    async onResponse({ response }) {
      if (!response.ok) {
        throw await createApiErrorFromResponse(response);
      }
      return response;
    },
    onError({ error, request }) {
      const timeoutSignal = timeoutSignals.get(request);
      const reason = request.signal.aborted
        ? request.signal.reason
        : timeoutSignal?.aborted
          ? timeoutSignal.reason
          : error;

      if (
        (timeoutSignal?.aborted && !request.signal.aborted) ||
        hasErrorName(reason, 'TimeoutError') ||
        hasErrorName(error, 'TimeoutError')
      ) {
        return new TransportError('timeout', error);
      }
      if (request.signal.aborted || hasErrorName(error, 'AbortError')) {
        return new TransportError('aborted', error);
      }
      if (error instanceof ProtocolError) {
        return error;
      }
      return new TransportError(error instanceof TypeError ? 'network' : 'unexpected', error);
    },
  });

  return client;
}

export type ApiHttpClient = ReturnType<typeof createApiClient>;
