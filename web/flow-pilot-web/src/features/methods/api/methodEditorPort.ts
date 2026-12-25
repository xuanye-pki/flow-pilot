import type { QueryClient } from '@tanstack/react-query';
import { ApiError } from '../../../infrastructure/http/apiError';
import { MethodCommandError, type MethodApiClient } from './methodApi';
import { methodQueryKeys } from './methodQueries';
import type { ReferenceScanProfile } from './methodContractTypes';
import type { MethodEditorErrorInfo, MethodEditorPort } from '../store/methodEditorTypes';

export type { MethodEditorErrorInfo, MethodEditorPort };

export function normalizeMethodEditorError(error: unknown): MethodEditorErrorInfo | null {
  if (error instanceof MethodCommandError) {
    return {
      kind: 'command',
      status: error.status,
      code: error.code,
      message: error.message,
      issues: error.issues,
      currentDraftVersion: error.currentDraftVersion,
      currentDraft: error.currentDraft,
    };
  }
  if (error instanceof ApiError) {
    return {
      kind: 'api',
      status: error.status,
      code: error.code,
      message: error.message,
      issues: [],
    };
  }
  return null;
}

/**
 * Adapts MethodApiClient (and an optional TanStack QueryClient for read-only caching)
 * to the narrow MethodEditorPort consumed by the editor session store.
 * Keeps HTTP/API/Query imports completely outside src/features/methods/store/*.
 */
export function createMethodEditorPort(
  api: MethodApiClient,
  queryClient?: QueryClient,
): MethodEditorPort {
  return {
    getMethod: (methodId) => {
      if (!queryClient) return api.getMethod(methodId);
      return queryClient.fetchQuery({
        queryKey: methodQueryKeys.detail(methodId),
        queryFn: () => api.getMethod(methodId),
        // Authoritative editor open/reload always verifies the latest server draft version.
        staleTime: 0,
      });
    },
    getCapabilities: () => {
      if (!queryClient) return api.getCapabilities();
      return queryClient.fetchQuery({
        queryKey: methodQueryKeys.lambda35Capabilities,
        queryFn: () => api.getCapabilities(),
        staleTime: Infinity,
      });
    },
    getReferenceScanProfile: async (instrumentModel) => {
      if (!queryClient) return api.getReferenceScanProfile(instrumentModel);
      // TanStack Query forbids undefined query results; normalize missing profiles to null in cache.
      const cached = await queryClient.fetchQuery<ReferenceScanProfile | null>({
        queryKey: methodQueryKeys.referenceScanProfile(instrumentModel),
        queryFn: async () => (await api.getReferenceScanProfile(instrumentModel)) ?? null,
        staleTime: Infinity,
      });
      return cached as ReferenceScanProfile;
    },
    create: async (payload, onDirectPost, preparedCopyVersion) => {
      const created = await (preparedCopyVersion !== undefined
        ? api.create(payload, onDirectPost, preparedCopyVersion)
        : onDirectPost
          ? api.create(payload, onDirectPost)
          : api.create(payload));
      queryClient?.setQueryData(methodQueryKeys.detail(created.methodId), created);
      return created;
    },
    saveDraft: async (methodId, payload, existingPair) => {
      const saved = existingPair !== undefined
        ? await api.saveDraft(methodId, payload, existingPair)
        : await api.saveDraft(methodId, payload);
      queryClient?.setQueryData(methodQueryKeys.detail(methodId), saved);
      return saved;
    },
    validate: (methodId, payload) => api.validate(methodId, payload),
    previewScan: (payload, signal) => api.previewScan(payload, signal),
    previewCalibration: (payload, signal) => api.previewCalibration(payload, signal),
    publish: (methodId, expectedDraftVersion, requestId, expectedLibraryVersion) =>
      api.publish(methodId, expectedDraftVersion, requestId, expectedLibraryVersion),
    transitionLifecycle: async (methodId, payload) => {
      const response = await api.transitionLifecycle(methodId, payload);
      queryClient?.setQueryData(methodQueryKeys.detail(methodId), response.method);
      return response;
    },
    normalizeError: normalizeMethodEditorError,
  };
}
