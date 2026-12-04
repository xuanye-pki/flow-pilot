import { describe, expect, it, vi } from 'vitest';
import { ApiError, ProtocolError, TransportError, requireData } from './apiError';
import { shouldRetryQuery } from '../query/queryClient';
import { createApiClient, type ApiHttpClient } from './client';
import { createHttpApiClient } from '../../features/measurement/acquisitionApi';

describe('infrastructure/http client', () => {
  it('handles 200 JSON, 204 No Content, and preserves falsy requireData values', async () => {
    const fetchImpl = vi.fn<typeof fetch>(async (input) => {
      const url = new URL(typeof input === 'string' ? input : input instanceof URL ? input.href : input.url, 'http://localhost');
      if (url.pathname === '/api/instruments') {
        return Response.json([]);
      }
      return new Response(null, { status: 204 });
    });

    const client = createApiClient({ fetchImpl });
    const listRes = await client.GET('/api/instruments');
    expect(requireData(listRes.data)).toEqual([]);

    expect(requireData(0)).toBe(0);
    expect(requireData(false)).toBe(false);
    expect(requireData(null)).toBeNull();
    expect(() => requireData(undefined)).toThrow(ProtocolError);

    const stopRes = await client.POST('/api/acquisitions/{id}/stop', {
      params: { path: { id: 'acq-1' } },
      body: { reason: 'done' },
    });
    expect(stopRes.response.status).toBe(204);
  });

  it('throws ApiError preserving Flow Pilot { code, message } payloads', async () => {
    const client = createApiClient({
      fetchImpl: async () =>
        Response.json(
          { code: 'CurrentInstrumentChanged', message: 'Selected instrument changed.' },
          { status: 409, headers: { 'X-Request-Id': 'req-409' } },
        ),
    });

    await expect(client.GET('/api/system/status')).rejects.toMatchObject({
      name: 'ApiError',
      status: 409,
      code: 'CurrentInstrumentChanged',
      message: 'Selected instrument changed.',
      requestId: 'req-409',
    });
  });

  it('throws ApiError preserving RFC 9457 ProblemDetails and validation errors', async () => {
    const client = createApiClient({
      fetchImpl: async () =>
        new Response(
          JSON.stringify({
            type: 'https://example.test/errors/persistence',
            title: 'Persistence not configured',
            status: 503,
            detail: 'PostgreSQL persistence is not configured.',
            traceId: 'trace-503',
            errors: { connectionString: ['Missing connection string'] },
          }),
          {
            status: 503,
            headers: {
              'Content-Type': 'application/problem+json',
              'Retry-After': '10',
            },
          },
        ),
    });

    await expect(client.GET('/api/acquisitions')).rejects.toMatchObject({
      name: 'ApiError',
      status: 503,
      code: 'Persistence not configured',
      message: 'PostgreSQL persistence is not configured.',
      retryAfter: '10',
      problem: {
        traceId: 'trace-503',
        errors: { connectionString: ['Missing connection string'] },
      },
    });
  });

  it('rejects empty 500 and HTML 502 responses without leaking HTML or succeeding', async () => {
    const empty500 = createApiClient({
      fetchImpl: async () => new Response(null, { status: 500, statusText: 'Internal Server Error' }),
    });
    await expect(empty500.GET('/api/system/status')).rejects.toMatchObject({
      name: 'ApiError',
      status: 500,
      code: 'HTTP_500',
    });

    const html502 = createApiClient({
      fetchImpl: async () =>
        new Response('<html><body>Secret Gateway Page</body></html>', {
          status: 502,
          statusText: 'Bad Gateway',
          headers: { 'Content-Type': 'text/html' },
        }),
    });
    let caught: unknown;
    try {
      await html502.GET('/api/system/status');
    } catch (err) {
      caught = err;
    }
    expect(caught).toBeInstanceOf(ApiError);
    expect((caught as ApiError).status).toBe(502);
    expect((caught as ApiError).message).not.toContain('Secret Gateway Page');
  });

  it('classifies network failures, timeouts, and caller aborts cleanly', async () => {
    const networkClient = createApiClient({
      fetchImpl: async () => {
        throw new TypeError('Failed to fetch');
      },
    });
    await expect(networkClient.GET('/api/system/status')).rejects.toMatchObject({
      name: 'TransportError',
      kind: 'network',
    });

    const timeoutClient = createApiClient({
      timeoutMs: 15,
      fetchImpl: (_input, init) =>
        new Promise<Response>((_resolve, reject) => {
          const onAbort = () =>
            reject(init?.signal?.reason ?? new DOMException('Timed out', 'TimeoutError'));
          if (init?.signal?.aborted) {
            onAbort();
            return;
          }
          init?.signal?.addEventListener('abort', onAbort, { once: true });
        }),
    });
    await expect(timeoutClient.GET('/api/system/status')).rejects.toMatchObject({
      name: 'TransportError',
      kind: 'timeout',
    });

    const callerController = new AbortController();
    const abortClient = createApiClient({
      timeoutMs: 5_000,
      fetchImpl: (_input, init) =>
        new Promise<Response>((_resolve, reject) => {
          const onAbort = () =>
            reject(new DOMException('The user aborted a request.', 'AbortError'));
          if (init?.signal?.aborted) {
            onAbort();
            return;
          }
          init?.signal?.addEventListener('abort', onAbort, { once: true });
        }),
    });
    const pending = abortClient.GET('/api/system/status', { signal: callerController.signal });
    callerController.abort();
    await expect(pending).rejects.toMatchObject({ name: 'TransportError', kind: 'aborted' });
  });

  it('rejects unexpected API origins in request middleware', async () => {
    const client = createApiClient({
      baseUrl: 'https://instrument.local',
      fetchImpl: async () => Response.json({}),
    });

    await expect(
      client.GET('/api/system/status', { baseUrl: 'https://evil.example' }),
    ).rejects.toBeInstanceOf(ProtocolError);
  });

  it('maps 404 to null only in getArtifactInfo while rethrowing 500', async () => {
    const notFoundApi = createHttpApiClient(async () =>
      Response.json({ code: 'NotFound', message: 'Missing artifact' }, { status: 404 }),
    );
    expect(await notFoundApi.getArtifactInfo('acq-1')).toBeNull();

    const errorApi = createHttpApiClient(async () => new Response(null, { status: 500 }));
    await expect(errorApi.getArtifactInfo('acq-1')).rejects.toMatchObject({
      name: 'ApiError',
      status: 500,
    });
  });

  it('normalizes body-read timeout after 200 headers into retryable TransportError and invalid JSON into ProtocolError', async () => {
    const bodyTimeoutClient = createApiClient({
      timeoutMs: 25,
      fetchImpl: async (_input, init) => {
        const signal = init?.signal;
        return new Response(
          new ReadableStream({
            start(controller) {
              const abortHandler = () => {
                controller.error(signal?.reason ?? new DOMException('Body read timed out', 'TimeoutError'));
              };
              if (signal?.aborted) {
                abortHandler();
                return;
              }
              signal?.addEventListener('abort', abortHandler, { once: true });
            },
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        );
      },
    });

    let caughtTimeout: unknown;
    try {
      await bodyTimeoutClient.GET('/api/system/status');
    } catch (err) {
      caughtTimeout = err;
    }
    expect(caughtTimeout).toBeInstanceOf(TransportError);
    expect(caughtTimeout).toMatchObject({ name: 'TransportError', kind: 'timeout' });
    expect(shouldRetryQuery(0, caughtTimeout)).toBe(true);

    const malformedJsonClient = createApiClient({
      fetchImpl: async () =>
        new Response('{not-valid-json', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    await expect(malformedJsonClient.GET('/api/system/status')).rejects.toBeInstanceOf(ProtocolError);
  });

  it('supports per-request timeoutMs override longer than client default', async () => {
    const client = createApiClient({
      timeoutMs: 20,
      fetchImpl: (_input, init) =>
        new Promise<Response>((resolve, reject) => {
          const timer = setTimeout(() => resolve(Response.json([])), 50);
          init?.signal?.addEventListener(
            'abort',
            () => {
              clearTimeout(timer);
              reject(init.signal?.reason ?? new DOMException('Timed out', 'TimeoutError'));
            },
            { once: true },
          );
        }),
    });

    await expect(client.GET('/api/instruments')).rejects.toMatchObject({
      name: 'TransportError',
      kind: 'timeout',
    });

    const { data } = await client.GET('/api/instruments', { timeoutMs: 500 });
    expect(data).toEqual([]);
  });

  it('normalizes 500 JSON error body read timeout into retryable TransportError while malformed 500 stays ApiError', async () => {
    const errorBodyTimeoutClient = createApiClient({
      timeoutMs: 25,
      fetchImpl: async (_input, init) => {
        const signal = init?.signal;
        return new Response(
          new ReadableStream({
            start(controller) {
              const abortHandler = () => {
                controller.error(signal?.reason ?? new DOMException('Error body timed out', 'TimeoutError'));
              };
              if (signal?.aborted) {
                abortHandler();
                return;
              }
              signal?.addEventListener('abort', abortHandler, { once: true });
            },
          }),
          { status: 500, headers: { 'Content-Type': 'application/json' } },
        );
      },
    });

    let caught: unknown;
    try {
      await errorBodyTimeoutClient.GET('/api/system/status');
    } catch (err) {
      caught = err;
    }
    expect(caught).toBeInstanceOf(TransportError);
    expect(caught).toMatchObject({ name: 'TransportError', kind: 'timeout' });
    expect(shouldRetryQuery(0, caught)).toBe(true);

    const malformedErrorJsonClient = createApiClient({
      fetchImpl: async () =>
        new Response('{bad-json', { status: 500, headers: { 'Content-Type': 'application/json' } }),
    });
    await expect(malformedErrorJsonClient.GET('/api/system/status')).rejects.toMatchObject({
      name: 'ApiError',
      status: 500,
      code: 'HTTP_500',
    });
  });

  it('enforces OpenAPI paths and request schemas at compile time', () => {
    function _typeLevelChecks(client: ApiHttpClient) {
      // @ts-expect-error invalid endpoint path must fail typecheck
      void client.GET('/api/non-existent-endpoint');

      // @ts-expect-error missing required start/end/interval fields must fail typecheck
      void client.POST('/api/acquisitions', { body: { sampleLabel: 'only-label' } });

      // @ts-expect-error missing required idempotencyKey query parameter must fail typecheck
      void client.GET('/api/acquisitions/by-idempotency-key');
    }
    expect(_typeLevelChecks).toBeTypeOf('function');
  });
});
