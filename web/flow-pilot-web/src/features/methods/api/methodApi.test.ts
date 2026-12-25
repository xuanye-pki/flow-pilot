import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../../../infrastructure/http/client';
import { createMethodApiClient, MethodCommandError, type CreateMethodPayload, type WavelengthScanMethodDetail } from './methodApi';

const requestId = '3dae7fb4-22dc-40fc-8a57-1b0ab4281265';
const create = { requestId, name: 'New Scan', configuration: { methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak' } } as const satisfies CreateMethodPayload;
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), {
  status, headers: { 'content-type': 'application/json' },
});

describe('method command receipt reconciliation', () => {
  it.each(['created', 'other success', 'receipt'] as const)('attests only the directly decoded 201 POST (%s)', async (mode) => {
    const fetchImpl = vi.fn<typeof fetch>();
    if (mode === 'receipt') fetchImpl.mockRejectedValueOnce(new TypeError('network error'));
    fetchImpl.mockResolvedValueOnce(json(mode === 'created' ? 201 : 200, { methodId: 'original' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const direct = vi.fn();
    const detail = await api.create(create, direct);
    expect(detail.methodId).toBe('original');
    if (mode === 'created') expect(direct.mock.calls[0]?.[0]).toBe(detail);
    expect(direct).toHaveBeenCalledTimes(mode === 'created' ? 1 : 0);
    expect(fetchImpl.mock.calls.map(([input]) => (input as Request).method)).toEqual(
      mode === 'receipt' ? ['POST', 'GET'] : ['POST'],
    );
  });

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


describe('prepared calibration Save As negotiation', () => {
  const header = 'X-FlowPilot-Prepared-Sample-Save-As';
  const prepared: CreateMethodPayload = { ...create, configuration: { methodType: 'WavelengthQuant', schemaVersion: 1,
    instrumentModel: 'Lambda 365+', wavelengths: [{ id: requestId, wavelengthNm: 562 }], analyticalWavelengthId: requestId,
    sampleTemplate: { preparationMode: 'DissolvedAndDilution', rows: [], columns: [] } },
    origin: { operation: 'SaveAs', sourceMethodId: requestId, sourceDraftVersion: 2 } };

  it('copies a clean explicit manual marker with ordinary create and the existing preparation header', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(201, { methodId: 'manual-copy' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const payload = { ...prepared, configuration: { ...prepared.configuration,
      sampleTemplate: { preparationMode: 'Concentration', rows: [], columns: [] } } };
    await expect(api.create(payload)).resolves.toMatchObject({ methodId: 'manual-copy' });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const submitted = fetchImpl.mock.calls[0]![0] as Request;
    expect(submitted.headers.get('X-FlowPilot-Quant-Preparation')).toBe('1');
    expect(submitted.headers.has(header)).toBe(false);
    expect(await submitted.json()).toEqual(payload);
  });

  it.each(['Clone', 'SaveAs'] as const)('negotiates dormant manual %s without the active-preparation copy header', async operation => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(201, { methodId: 'dormant-copy' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const payload: CreateMethodPayload = {
      ...prepared, origin: { operation, sourceMethodId: requestId, sourceDraftVersion: 2 },
      configuration: { ...prepared.configuration, sampleTemplate: { preparationMode: 'Concentration', columns: [], rows: [{
        id: requestId, sampleId: 'Sample', type: 'Sample', groupId: null, description: null, comments: null,
        concentration: null, factor: null, values: {},
        dissolvedSolid: { weightMg: '0005.00000', preparationVolumeMl: null,
          dilution: { aliquotVolumeMl: null, finalVolumeMl: null } },
      }] } },
    };
    await expect(api.create(payload)).resolves.toMatchObject({ methodId: 'dormant-copy' });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const request = fetchImpl.mock.calls[0]![0] as Request;
    expect(request.headers.get('X-FlowPilot-Manual-Dormant-Copy')).toBe('1');
    expect(request.headers.get('X-FlowPilot-Quant-Preparation')).toBe('1');
    expect(request.headers.get('X-FlowPilot-Quant-Dilution')).toBe('1');
    expect(request.headers.has(header)).toBe(false);
    expect(await request.json()).toEqual(payload);
  });

  it('keeps V1 default, requests V2 only for the exact prepared edit payload, and does not retry a rejected old Server', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(201, { methodId: 'legacy' }))
      .mockResolvedValueOnce(json(400, { code: 'MethodPreparedCopyUnavailable' }))
      .mockResolvedValueOnce(json(201, { methodId: 'calibration-copy' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const payload: CreateMethodPayload = { ...prepared,
      preparedCalibrationEdits: [{ rowId: requestId, response: null, excluded: false }] };

    await expect(api.create(prepared)).resolves.toMatchObject({ methodId: 'legacy' });
    await expect(api.create(payload)).rejects.toMatchObject({ status: 400, code: 'MethodPreparedCopyUnavailable' });
    expect(fetchImpl).toHaveBeenCalledTimes(2);
    await expect(api.create(payload)).resolves.toMatchObject({ methodId: 'calibration-copy' });

    const requests = fetchImpl.mock.calls.map(([input]) => input as Request);
    expect(requests.map(({ method }) => method)).toEqual(['POST', 'POST', 'POST']);
    expect(requests.map(request => request.headers.get(header))).toEqual(['1', '2', '2']);
    expect(await requests[0]!.json()).not.toHaveProperty('preparedCalibrationEdits');
    expect(await requests[1]!.json()).toEqual(await requests[2]!.json());
  });

  it('uses V3 only for declared quant fields and does not retry an old Server refusal', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(400, { code: 'MethodPreparedCopyUnavailable' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const payload: CreateMethodPayload = { ...prepared,
      preparedQuantEdits: { editComponentName: false, editScanStart: false, editScanEnd: false, wavelengthIds: [requestId] } };
    await expect(api.create(payload)).rejects.toMatchObject({ status: 400, code: 'MethodPreparedCopyUnavailable' });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const submitted = fetchImpl.mock.calls[0]![0] as Request;
    expect(submitted.headers.get(header)).toBe('3');
    expect(await submitted.json()).toEqual(payload);
  });

  it('sends negotiated V4 only in the header, without changing the existing typed body or receipt protocol', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValueOnce(new TypeError('network error'))
      .mockResolvedValueOnce(json(200, { methodId: 'composed-copy' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const body: CreateMethodPayload = { ...prepared,
      preparedCalibrationEdits: [{ rowId: requestId, response: null, excluded: true }],
      preparedQuantEdits: { editComponentName: true, editScanStart: false, editScanEnd: false, wavelengthIds: [] } };
    await expect(api.create(body, undefined, 4)).resolves.toMatchObject({ methodId: 'composed-copy' });
    const [post, receipt] = fetchImpl.mock.calls.map(([input]) => input as Request);
    expect(post?.method).toBe('POST');
    expect(post?.headers.get(header)).toBe('4');
    expect(post?.headers.get('X-FlowPilot-Quant-Preparation')).toBe('1');
    expect(await post?.json()).toEqual(body);
    expect(receipt?.method).toBe('GET');
    expect(receipt?.headers.has(header)).toBe(false);
    expect(receipt?.url).toContain(`/api/methods/commands/create/${body.requestId}`);
  });

  it('uses exact V5 opt-in for preparation-role edits without new body members or fallback', async () => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(json(400, { code: 'MethodPreparedCopyUnavailable' }))
      .mockResolvedValueOnce(json(201, { methodId: 'prepared-copy' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.create(prepared, undefined, 5)).rejects.toMatchObject({ status: 400, code: 'MethodPreparedCopyUnavailable' });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    await expect(api.create(prepared, undefined, 5)).resolves.toMatchObject({ methodId: 'prepared-copy' });
    const requests = fetchImpl.mock.calls.map(([request]) => request as Request);
    expect(requests.map(request => request.headers.get(header))).toEqual(['5', '5']);
    expect(await requests[0]?.json()).toEqual(prepared);
    expect(await requests[1]?.json()).toEqual(prepared);
  });

  it('uses one V6 header with only the typed working-copy intent and no automatic downgrade', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(400, { code: 'InvalidMethodDraft' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    const body: CreateMethodPayload = { ...prepared,
      preparedCalibrationModelEdits: { editCurveType: false, editForceZero: false, editStandardLevel: true,
        editFactor: false, editSlope: false, editIntercept: false } };
    await expect(api.create(body, undefined, 6)).rejects.toMatchObject({ status: 400 });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const submitted = fetchImpl.mock.calls[0]![0] as Request;
    expect(submitted.headers.get(header)).toBe('6');
    expect(await submitted.json()).toEqual(body);
  });
});

describe('Peak Table threshold compatibility', () => {
  const header = 'X-FlowPilot-Peak-Thresholds';
  const pairConfiguration = { ...create.configuration, processing: { preProcessChain: [{
    id: '88618acf-6009-4492-8a10-86bf12434377', name: 'Peak Table', type: 'PeakTable', enabled: false,
    dependsOn: [], parameters: { threshold: '0.1000', thresholdA: '0.72', thresholdT: '98' },
  }], postProcessChain: [] } };

  it('will not accept a paired draft from a Server without an affirmative response', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(200, { configuration: pairConfiguration }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.getMethod('method')).rejects.toMatchObject({ name: 'ProtocolError' });
    expect((fetchImpl.mock.calls[0][0] as Request).headers.get(header)).toBe('1');
  });

  it('checks capability before any create or write that could strip a previously opted-in pair', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation(async () => json(200, {}));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.create({ ...create, configuration: pairConfiguration }))
      .rejects.toMatchObject({ code: 'MethodPeakThresholdsClientUnsupported' });
    await expect(api.saveDraft('method', { expectedDraftVersion: 2, name: 'Edited', configuration: create.configuration }, true))
      .rejects.toMatchObject({ code: 'MethodPeakThresholdsClientUnsupported' });
    expect(fetchImpl.mock.calls.map(([input]) => (input as Request).method)).toEqual(['GET', 'GET']);
  });

  it('sends the exact dormant value and pair with the supported version header', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(200, { scanPeakThresholdPairVersion: 1 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ configuration: pairConfiguration }), { status: 200,
        headers: { [header]: '1', 'content-type': 'application/json' } }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));
    await expect(api.create({ ...create, configuration: pairConfiguration })).resolves.toMatchObject({ configuration: pairConfiguration });
    const submitted = fetchImpl.mock.calls[1][0] as Request;
    expect(submitted.headers.get(header)).toBe('1');
    expect(await submitted.json()).toMatchObject({ configuration: pairConfiguration });
  });
});

describe('409 conflict draft runtime validation', () => {
  const validDetail: WavelengthScanMethodDetail = {
    methodId: 'method-1',
    methodCode: 'M-001',
    name: 'Conflict Method',
    description: null,
    acquisitionType: 'MpWavelengthScan',
    draftVersion: 3,
    configuration: {
      methodType: 'Scan',
      schemaVersion: 1,
      instrumentModel: 'Lambda 35 Peak',
    },
    effectiveLampSwitchWavelengthNm: 340,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    createdAtUtc: '2026-12-25T10:00:00Z',
    updatedAtUtc: '2026-12-25T10:05:00Z',
  };

  it('returns the validated draft directly from a valid 409 currentDraft payload without extra GET', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValueOnce(json(409, {
      code: 'MethodDraftVersionConflict',
      message: 'Conflict at v3',
      currentDraftVersion: 3,
      currentDraft: validDetail,
    }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));

    let caught: unknown;
    try {
      await api.saveDraft('method-1', {
        expectedDraftVersion: 2,
        name: 'Local Edit',
        configuration: create.configuration,
      });
    } catch (error) {
      caught = error;
    }

    expect(caught).toBeInstanceOf(MethodCommandError);
    expect(caught).toMatchObject({
      status: 409,
      code: 'MethodDraftVersionConflict',
      currentDraftVersion: 3,
      currentDraft: validDetail,
    });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it.each(['saveDraft', 'publish'] as const)('falls back to authoritative getMethod when %s 409 draft payload is malformed', async (operation) => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(json(409, {
        code: 'MethodDraftVersionConflict',
        currentDraftVersion: 3,
        currentDraft: { methodId: 'method-1', draftVersion: 'not-a-number' },
      }))
      .mockResolvedValueOnce(json(200, validDetail));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));

    let caught: unknown;
    try {
      if (operation === 'saveDraft') {
        await api.saveDraft('method-1', {
          expectedDraftVersion: 2,
          name: 'Local Edit',
          configuration: create.configuration,
        });
      } else {
        await api.publish('method-1', 2, requestId);
      }
    } catch (error) {
      caught = error;
    }

    expect(caught).toBeInstanceOf(MethodCommandError);
    expect(caught).toMatchObject({
      status: 409,
      code: 'MethodDraftVersionConflict',
      currentDraftVersion: 3,
      currentDraft: validDetail,
    });
    const requests = fetchImpl.mock.calls.map(([input]) => input as Request);
    expect(requests.map((r) => r.method)).toEqual([operation === 'saveDraft' ? 'PUT' : 'POST', 'GET']);
    expect(new URL(requests[1]!.url).pathname).toBe('/api/methods/method-1');
  });

  it('throws 409 without corrupt currentDraft if malformed 409 payload triggers a failing getMethod fallback', async () => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(json(409, {
        code: 'MethodDraftVersionConflict',
        currentDraftVersion: 3,
        currentMethod: { bogus: true },
      }))
      .mockResolvedValueOnce(json(500, { code: 'ServerError', message: 'Boom' }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));

    let caught: unknown;
    try {
      await api.saveDraft('method-1', {
        expectedDraftVersion: 2,
        name: 'Local Edit',
        configuration: create.configuration,
      });
    } catch (error) {
      caught = error;
    }

    expect(caught).toBeInstanceOf(MethodCommandError);
    const err = caught as MethodCommandError;
    expect(err.status).toBe(409);
    expect(err.currentDraftVersion).toBe(3);
    expect(err.currentDraft).toBeUndefined();
    expect(fetchImpl).toHaveBeenCalledTimes(2);
  });

  it('also rejects a fallback getMethod payload if it fails schema validation', async () => {
    const fetchImpl = vi.fn<typeof fetch>()
      .mockResolvedValueOnce(json(409, {
        code: 'MethodDraftVersionConflict',
        currentDraftVersion: 3,
        currentDraft: { methodId: 123 },
      }))
      .mockResolvedValueOnce(json(200, { corrupted: true }));
    const api = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl }));

    let caught: unknown;
    try {
      await api.saveDraft('method-1', {
        expectedDraftVersion: 2,
        name: 'Local Edit',
        configuration: create.configuration,
      });
    } catch (error) {
      caught = error;
    }

    expect(caught).toBeInstanceOf(MethodCommandError);
    expect((caught as MethodCommandError).currentDraft).toBeUndefined();
  });
});
