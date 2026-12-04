import createClient, { type Client } from 'openapi-fetch';
import type { paths } from './generated/schema';
import { ApiError, createApiErrorFromResponse, ProtocolError, TransportError } from './apiError';

export const DEFAULT_JSON_TIMEOUT_MS = 15_000;
export const DEVICE_CONTROL_TIMEOUT_MS = 60_000;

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

export function normalizeTransportError(
  error: unknown,
  request?: Request,
  timeoutSignal?: AbortSignal,
): Error {
  if (error instanceof ApiError || error instanceof TransportError || error instanceof ProtocolError) {
    return error;
  }

  const reason = request?.signal.aborted
    ? request.signal.reason
    : timeoutSignal?.aborted
      ? timeoutSignal.reason
      : error;

  if (
    (timeoutSignal?.aborted && !request?.signal.aborted) ||
    hasErrorName(reason, 'TimeoutError') ||
    hasErrorName(error, 'TimeoutError')
  ) {
    return new TransportError('timeout', error);
  }

  if (request?.signal.aborted || hasErrorName(error, 'AbortError')) {
    return new TransportError('aborted', error);
  }

  if (error instanceof SyntaxError) {
    return new ProtocolError('Invalid JSON response body');
  }

  if (error instanceof TypeError) {
    return new TransportError('network', error);
  }

  return new TransportError('unexpected', error);
}

export function createApiClient(options: ApiClientOptions = {}): Client<paths> {
  const { baseUrl, origin: apiOrigin } = resolveApiBase(options.baseUrl);
  const rawFetch = options.fetchImpl ?? globalThis.fetch.bind(globalThis);
  const defaultTimeoutMs = options.timeoutMs ?? DEFAULT_JSON_TIMEOUT_MS;

  const client = createClient<paths>({
    baseUrl,
    redirect: 'error',
    cache: 'no-store',
    fetch: (request) => rawFetch(request),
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
  });

  async function executeWithErrorBoundary(
    invoke: (perRequestFetch: (request: Request) => Promise<Response>) => Promise<unknown>,
    effectiveTimeoutMs: number,
    customFetch?: typeof fetch,
  ) {
    let capturedRequest: Request | undefined;
    let capturedTimeoutSignal: AbortSignal | undefined;
    const baseFetch = customFetch ?? rawFetch;

    const perRequestFetch = (request: Request) => {
      capturedRequest = request;
      if (
        effectiveTimeoutMs > 0 &&
        typeof AbortSignal !== 'undefined' &&
        typeof AbortSignal.timeout === 'function'
      ) {
        const timeoutSignal = AbortSignal.timeout(effectiveTimeoutMs);
        capturedTimeoutSignal = timeoutSignal;
        const signal =
          typeof AbortSignal.any === 'function'
            ? AbortSignal.any([request.signal, timeoutSignal])
            : timeoutSignal;
        return baseFetch(request, { signal });
      }
      return baseFetch(request);
    };

    try {
      return await invoke(perRequestFetch);
    } catch (err) {
      throw normalizeTransportError(err, capturedRequest, capturedTimeoutSignal);
    }
  }

  function wrapMethod<M>(method: M): M {
    return ((url: unknown, init?: Record<string, unknown>) => {
      const { timeoutMs, fetch: customFetch, ...restInit } = init ?? {};
      const effectiveTimeoutMs = typeof timeoutMs === 'number' ? timeoutMs : defaultTimeoutMs;
      return executeWithErrorBoundary(
        (perRequestFetch) =>
          (method as unknown as (u: unknown, i: Record<string, unknown>) => Promise<unknown>)(url, {
            ...restInit,
            fetch: perRequestFetch,
          }),
        effectiveTimeoutMs,
        typeof customFetch === 'function' ? (customFetch as typeof fetch) : undefined,
      );
    }) as unknown as M;
  }

  return {
    request: ((method: unknown, url: unknown, init?: Record<string, unknown>) => {
      const { timeoutMs, fetch: customFetch, ...restInit } = init ?? {};
      const effectiveTimeoutMs = typeof timeoutMs === 'number' ? timeoutMs : defaultTimeoutMs;
      return executeWithErrorBoundary(
        (perRequestFetch) =>
          client.request(method as never, url as never, {
            ...restInit,
            fetch: perRequestFetch,
          } as never),
        effectiveTimeoutMs,
        typeof customFetch === 'function' ? (customFetch as typeof fetch) : undefined,
      );
    }) as Client<paths>['request'],
    GET: wrapMethod(client.GET),
    PUT: wrapMethod(client.PUT),
    POST: wrapMethod(client.POST),
    DELETE: wrapMethod(client.DELETE),
    OPTIONS: wrapMethod(client.OPTIONS),
    HEAD: wrapMethod(client.HEAD),
    PATCH: wrapMethod(client.PATCH),
    TRACE: wrapMethod(client.TRACE),
    use: (...middleware) => client.use(...middleware),
    eject: (...middleware) => client.eject(...middleware),
  };
}

export type ApiHttpClient = ReturnType<typeof createApiClient>;
