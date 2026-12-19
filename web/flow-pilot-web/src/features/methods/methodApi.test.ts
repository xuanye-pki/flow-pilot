import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../../infrastructure/http/client';
import { createMethodApiClient, type CreateMethodPayload } from './methodApi';

const requestId = '3dae7fb4-22dc-40fc-8a57-1b0ab4281265';
const create = { requestId, name: 'New Scan', configuration: { methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak' } } as const satisfies CreateMethodPayload;
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), {
  status, headers: { 'content-type': 'application/json' },
});

describe('method command receipt reconciliation', () => {
  it.each(['create', 'publish'] as const)('checks the original %s request without re-POST after losing the response', async (kind) => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockRejectedValueOnce(new TypeError('network error'))
      .mockResolvedValueOnce(json(200, { methodId: 'original' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const result = kind === 'create' ? await api.create(create) : await api.publish('method', 3, requestId);
    expect(result.methodId).toBe('original');
    const requests = fetchImpl.mock.calls.map(([input]) => input as Request);
    expect(requests.map(({ method }) => method)).toEqual(['POST', 'GET']);
    expect(await requests[0]!.json()).toMatchObject({ requestId });
    expect(new URL(requests[1]!.url).pathname).toBe(`/api/methods/commands/${kind}/${requestId}`);
  });

  it('retains the uncertain network result when a legacy caller cannot query a receipt', async () => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockRejectedValueOnce(new TypeError('network error'))
      .mockResolvedValueOnce(json(401, { code: 'MethodReceiptRequiresVerifiedIdentity' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.create(create)).rejects.toMatchObject({ kind: 'network' });
    expect(fetchImpl.mock.calls.map(([input]) => (input as Request).method)).toEqual(['POST', 'GET']);
  });

  it('does not perform a lookup for a definitive 409 request digest conflict', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(409, { code: 'MethodCreateRequestConflict' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.create(create)).rejects.toMatchObject({ status: 409, code: 'MethodCreateRequestConflict' });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});
