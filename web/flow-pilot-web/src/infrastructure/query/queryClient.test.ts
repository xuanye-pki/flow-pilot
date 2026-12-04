import { describe, expect, it } from 'vitest';
import { ApiError, TransportError } from '../http/apiError';
import { createWorkbenchQueryClient, shouldRetryQuery } from './queryClient';

describe('infrastructure/query queryClient', () => {
  it('configures safe mutation defaults (no automatic retry, networkMode always)', () => {
    const client = createWorkbenchQueryClient();
    const defaults = client.getDefaultOptions();
    expect(defaults.mutations?.retry).toBe(false);
    expect(defaults.mutations?.networkMode).toBe('always');
  });

  it('retries only transient 502/503/504 without Retry-After and network/timeout errors up to 2 times', () => {
    expect(shouldRetryQuery(0, new ApiError(503, 'HTTP_503', 'Unavailable'))).toBe(true);
    expect(shouldRetryQuery(1, new ApiError(502, 'HTTP_502', 'Bad gateway'))).toBe(true);
    expect(shouldRetryQuery(2, new ApiError(504, 'HTTP_504', 'Gateway timeout'))).toBe(false);
    expect(shouldRetryQuery(0, new ApiError(503, 'HTTP_503', 'Backoff', undefined, undefined, '5'))).toBe(false);

    for (const status of [400, 401, 403, 404, 409, 500]) {
      expect(shouldRetryQuery(0, new ApiError(status, `HTTP_${status}`, 'Error'))).toBe(false);
    }

    expect(shouldRetryQuery(0, new TransportError('network', new TypeError('offline')))).toBe(true);
    expect(shouldRetryQuery(0, new TransportError('timeout', new DOMException('timeout', 'TimeoutError')))).toBe(true);
    expect(shouldRetryQuery(0, new TransportError('aborted', new DOMException('abort', 'AbortError')))).toBe(false);
    expect(shouldRetryQuery(0, new Error('unknown'))).toBe(false);
  });
});
