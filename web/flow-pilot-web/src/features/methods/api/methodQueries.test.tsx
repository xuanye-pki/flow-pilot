import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../infrastructure/http/apiError';
import { MethodCommandError } from './methodApi';
import { createFakeMethodApi } from './methodApiTestHelper';
import type { Lambda35PeakCapabilities, ReferenceScanProfile, WavelengthScanMethodDetail } from './methodContractTypes';
import { createMethodEditorPort } from './methodEditorPort';
import { methodFoldersKey, methodQueryKeys, methodsListKey, useMethodLifecycleEventsQuery } from './methodQueries';

const capabilities = {
  targetModel: 'Lambda 35 Peak',
  acquisitionType: 'Scan',
  minWavelengthNm: 190,
  maxWavelengthNm: 1100,
  wavelengthMaxDecimals: 1,
  minIntervalNm: 0.1,
  maxIntervalNm: 10,
  intervalMaxDecimals: 1,
  maxPointCount: 20_000,
  supportedModes: ['Absorbance'],
  supportedScanSpeedCodes: [7],
  supportedSlitBandwidthsNm: [2],
  defaultLampSwitchWavelengthNm: 340,
  minLampSwitchWavelengthNm: 300,
  maxLampSwitchWavelengthNm: 400,
} as unknown as Lambda35PeakCapabilities;

const referenceProfile = {
  targetModel: 'Lambda 365+',
  defaults: {
    startWavelengthNm: 600,
    endWavelengthNm: 400,
    intervalNm: 1,
    speedNmPerMin: 240,
    measurementMode: 'Absorbance',
    slitBandwidthNm: 2,
    uvLampEnabled: true,
    visibleLampEnabled: true,
    lampSwitchWavelengthNm: 340,
  },
  speeds: [240],
  slits: [2],
} as unknown as ReferenceScanProfile;

const sampleDetail = {
  methodId: 'm-1',
  methodCode: 'M-001',
  name: 'Scan Method',
  description: null,
  acquisitionType: 'Scan',
  draftVersion: 2,
  configuration: {
    methodType: 'Scan',
    schemaVersion: 1,
    instrumentModel: 'Lambda 35 Peak',
    acquisition: {
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
    },
  },
  effectiveLampSwitchWavelengthNm: 340,
  hasUnpublishedChanges: true,
  latestPublishedRevision: null,
  revisions: [],
  createdAtUtc: '2026-12-25T00:00:00Z',
  updatedAtUtc: '2026-12-25T00:00:00Z',
} as unknown as WavelengthScanMethodDetail;

describe('methodQueries and createMethodEditorPort', () => {
  it('preserves legacy invalidation prefixes in methodQueryKeys', () => {
    expect(methodQueryKeys.list).toEqual(['methods', 'list']);
    expect(methodsListKey).toEqual(['methods', 'list']);
    expect(methodQueryKeys.folders).toEqual(['methods', 'folders']);
    expect(methodFoldersKey).toEqual(['methods', 'folders']);
    expect(methodQueryKeys.cloneSources('abc', 1)).toEqual(['methods', 'list', 'clone-sources', 'abc', 1]);
    expect(methodQueryKeys.detail('m-1')).toEqual(['methods', 'detail', 'm-1']);
    expect(methodQueryKeys.libraryInspectorForMethod('m-1')).toEqual(['methods', 'library-inspector', 'm-1']);
  });

  it('invalidates only the target method draftVersion inspector entries with libraryInspectorForMethod', async () => {
    const queryClient = new QueryClient();
    const targetKey = methodQueryKeys.libraryInspector('m-1', 2);
    const otherKey = methodQueryKeys.libraryInspector('m-2', 1);
    queryClient.setQueryData(targetKey, sampleDetail);
    queryClient.setQueryData(otherKey, { ...sampleDetail, methodId: 'm-2' });

    await queryClient.invalidateQueries({ queryKey: methodQueryKeys.libraryInspectorForMethod('m-1') });

    expect(queryClient.getQueryState(targetKey)?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(otherKey)?.isInvalidated).toBe(false);
  });

  it('caches capabilities and reference profiles via TanStack Query while refreshing getMethod on demand', async () => {
    const queryClient = new QueryClient();
    const api = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilities),
      getReferenceScanProfile: vi.fn(async () => referenceProfile),
      getMethod: vi.fn(async () => sampleDetail),
    });
    const port = createMethodEditorPort(api, queryClient);

    const [cap1, cap2] = await Promise.all([port.getCapabilities(), port.getCapabilities()]);
    expect(cap1).toEqual(capabilities);
    expect(cap2).toEqual(capabilities);
    expect(api.getCapabilities).toHaveBeenCalledTimes(1);

    await port.getReferenceScanProfile('Lambda 365+');
    await port.getReferenceScanProfile('Lambda 365+');
    expect(api.getReferenceScanProfile).toHaveBeenCalledTimes(1);

    // getMethod uses staleTime: 0 so opening/reloading verifies latest server draft version.
    await port.getMethod('m-1');
    expect(queryClient.getQueryData(methodQueryKeys.detail('m-1'))).toEqual(sampleDetail);
    await port.getMethod('m-1');
    expect(api.getMethod).toHaveBeenCalledTimes(2);
  });

  it('normalizes missing reference scan profiles to null so TanStack Query does not throw', async () => {
    const queryClient = new QueryClient();
    const api = createFakeMethodApi({
      getReferenceScanProfile: vi.fn(async () => undefined as unknown as ReferenceScanProfile),
    });
    const port = createMethodEditorPort(api, queryClient);

    const profile = await port.getReferenceScanProfile('Lambda 365+');
    expect(profile).toBeNull();
    expect(queryClient.getQueryData(methodQueryKeys.referenceScanProfile('Lambda 365+'))).toBeNull();
  });

  it('normalizes MethodCommandError, ApiError, and unknown errors across the port boundary', () => {
    const port = createMethodEditorPort(createFakeMethodApi());

    const commandError = new MethodCommandError(
      409,
      'MethodDraftVersionConflict',
      'Conflict',
      [],
      3,
      sampleDetail,
    );
    expect(port.normalizeError(commandError)).toEqual({
      kind: 'command',
      status: 409,
      code: 'MethodDraftVersionConflict',
      message: 'Conflict',
      issues: [],
      currentDraftVersion: 3,
      currentDraft: sampleDetail,
    });

    const apiError = new ApiError(503, 'ServiceUnavailable', 'Unavailable');
    expect(port.normalizeError(apiError)).toEqual({
      kind: 'api',
      status: 503,
      code: 'ServiceUnavailable',
      message: 'Unavailable',
      issues: [],
    });

    expect(port.normalizeError(new Error('unexpected'))).toBeNull();
  });

  it('fetches lifecycle events through TanStack Query only when enabled', async () => {
    const queryClient = new QueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    );
    const api = createFakeMethodApi({
      listLifecycleEvents: vi.fn(async () => [
        {
          eventId: 'ev-1',
          methodId: 'm-1',
          action: 'lock',
          fromStatus: 'draft',
          toStatus: 'locked',
          methodVersion: 1,
          draftVersion: 2,
          actorName: 'Operator',
          reason: 'Ready',
          occurredAtUtc: '2026-12-25T00:00:00Z',
        },
      ] as never),
    });

    const disabled = renderHook(
      () => useMethodLifecycleEventsQuery(api, 'm-1', 1, 'draft', false),
      { wrapper },
    );
    expect(disabled.result.current.fetchStatus).toBe('idle');
    expect(api.listLifecycleEvents).not.toHaveBeenCalled();

    const enabled = renderHook(
      () => useMethodLifecycleEventsQuery(api, 'm-1', 1, 'draft', true),
      { wrapper },
    );
    await waitFor(() => expect(enabled.result.current.isSuccess).toBe(true));
    expect(enabled.result.current.data).toHaveLength(1);
    expect(api.listLifecycleEvents).toHaveBeenCalledWith('m-1');
  });
});
