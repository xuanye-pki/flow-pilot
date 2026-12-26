import { useQuery, type UseQueryOptions } from '@tanstack/react-query';
import type { MethodApiClient } from './methodApi';
import type {
  Lambda35PeakCapabilities,
  MethodArchivePreview,
  MethodCapability,
  MethodFolder,
  MethodFolderDeleteImpact,
  MethodFolderPermissions,
  MethodLibraryPage,
  MethodLibraryQuery,
  MethodLifecycleEvent,
  ReferenceScanProfile,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
} from './methodContractTypes';

// Preserve the legacy prefix keys used by workbench invalidations and existing tests.
export const methodsListKey = ['methods', 'list'] as const;
export const methodFoldersKey = ['methods', 'folders'] as const;

export const methodQueryKeys = {
  all: ['methods'] as const,
  list: methodsListKey,
  library: (query: MethodLibraryQuery, tabFavorites: readonly string[] | null) =>
    [...methodsListKey, 'library', query, tabFavorites] as const,
  cloneSources: (queryText: string, page: number) =>
    [...methodsListKey, 'clone-sources', queryText, page] as const,
  folders: methodFoldersKey,
  folderPermissions: ['method-folder-permissions'] as const,
  folderDeletionPreview: (folderId: string) =>
    ['method-folder-deletion-preview', folderId] as const,
  archivePreview: (methodId: string) =>
    ['method-archive-preview', methodId] as const,
  capabilities: ['methods', 'capabilities'] as const,
  lambda35Capabilities: ['methods', 'prepared-clone-capability'] as const,
  referenceScanProfile: (instrumentModel: string) =>
    ['methods', 'reference-scan-profile', instrumentModel] as const,
  detail: (methodId: string) =>
    ['methods', 'detail', methodId] as const,
  libraryInspector: (methodId?: string, draftVersion?: number) =>
    ['methods', 'library-inspector', methodId, draftVersion] as const,
  libraryInspectorForMethod: (methodId: string) =>
    ['methods', 'library-inspector', methodId] as const,
  libraryInspectorAll: ['methods', 'library-inspector'] as const,
  cloneSource: (methodId?: string, draftVersion?: number) =>
    ['methods', 'clone-source', methodId, draftVersion] as const,
  copySourceFolder: (dialogId: string, methodId: string, version: number) =>
    ['method-copy-source-folder', dialogId, methodId, version] as const,
  revision: (revisionId: string) =>
    ['methods', 'revision', revisionId] as const,
  lifecycleEvents: (methodId: string, methodVersion?: number | null, lifecycleStatus?: string | null) =>
    ['methods', 'lifecycle-events', methodId, methodVersion ?? null, lifecycleStatus ?? null] as const,
} as const;

export function useMethodFoldersQuery(
  api: Pick<MethodApiClient, 'listFolders'>,
  options?: Pick<UseQueryOptions<MethodFolder[]>, 'enabled' | 'refetchOnMount'>,
) {
  return useQuery({
    queryKey: methodQueryKeys.folders,
    queryFn: () => api.listFolders(),
    ...options,
  });
}

export function useMethodFolderPermissionsQuery(
  api: Pick<MethodApiClient, 'getFolderPermissions'>,
) {
  return useQuery<MethodFolderPermissions>({
    queryKey: methodQueryKeys.folderPermissions,
    queryFn: () => api.getFolderPermissions(),
    retry: false,
  });
}

export function useMethodFolderDeletionPreviewQuery(
  folderId: string,
  getImpact: MethodApiClient['getFolderDeleteImpact'],
) {
  return useQuery<MethodFolderDeleteImpact>({
    // Do not replace the reviewed set when the window regains focus or connectivity.
    queryKey: methodQueryKeys.folderDeletionPreview(folderId),
    queryFn: () => getImpact(folderId),
    refetchOnMount: 'always',
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });
}

export function useMethodLibraryQuery(
  api: Pick<MethodApiClient, 'browseLibrary'>,
  browseQuery: MethodLibraryQuery,
  onlyFavorites: boolean,
  tabFavorites: readonly string[],
  page: number,
  pageSize: number,
) {
  return useQuery<MethodLibraryPage>({
    queryKey: methodQueryKeys.library(browseQuery, onlyFavorites ? tabFavorites : null),
    queryFn: async ({ signal }) => {
      const response = await api.browseLibrary(browseQuery);
      if (response.canFavorite || !onlyFavorites || !tabFavorites.length) return response;

      // Tab bookmarks are never sent as a user's personal favorites. Preserve server ordering across pages.
      const remaining = new Set(tabFavorites);
      const matches = [];
      for (let index = 0; remaining.size; index++) {
        signal.throwIfAborted();
        const batch = await api.browseLibrary({ ...browseQuery, FavoritesOnly: false, PageSize: 100, Page: index });
        if (batch.canFavorite) return api.browseLibrary(browseQuery);
        for (const item of batch.items) if (remaining.delete(item.method.methodId)) matches.push(item);
        if (!batch.items.length || (index + 1) * 100 >= batch.totalCount) break;
      }
      return { ...response, totalCount: matches.length, items: matches.slice(page * pageSize, (page + 1) * pageSize) };
    },
  });
}

export function useMethodDetailQuery(
  api: Pick<MethodApiClient, 'getMethod'>,
  methodId: string | undefined,
  queryKey: readonly unknown[],
  enabled: boolean,
  options?: Pick<UseQueryOptions<WavelengthScanMethodDetail>, 'staleTime'>,
) {
  return useQuery<WavelengthScanMethodDetail>({
    queryKey,
    queryFn: () => api.getMethod(methodId!),
    enabled: enabled && Boolean(methodId),
    ...options,
  });
}

export function useMethodCapabilitiesQuery(
  api: Pick<MethodApiClient, 'methodCapabilities'>,
) {
  return useQuery<MethodCapability[]>({
    queryKey: methodQueryKeys.capabilities,
    queryFn: () => api.methodCapabilities(),
    staleTime: Infinity,
  });
}

export function useLambda35CapabilitiesQuery(
  api: Pick<MethodApiClient, 'getCapabilities'>,
  enabled: boolean,
) {
  return useQuery<Lambda35PeakCapabilities>({
    queryKey: methodQueryKeys.lambda35Capabilities,
    queryFn: () => api.getCapabilities(),
    enabled,
  });
}

export function useCloneSourcesQuery(
  api: Pick<MethodApiClient, 'browseLibrary'>,
  queryText: string,
  sourcePage: number,
  pageSize: number,
  enabled: boolean,
) {
  return useQuery<MethodLibraryPage>({
    queryKey: methodQueryKeys.cloneSources(queryText, sourcePage),
    queryFn: () => api.browseLibrary({ Query: queryText || undefined, Page: sourcePage, PageSize: pageSize }),
    enabled,
  });
}

export function useMethodRevisionQuery(
  api: Pick<MethodApiClient, 'getRevision'>,
  revisionId: string,
) {
  return useQuery<WavelengthScanMethodRevision>({
    queryKey: methodQueryKeys.revision(revisionId),
    queryFn: () => api.getRevision(revisionId),
  });
}

export function useMethodLifecycleEventsQuery(
  api: Pick<MethodApiClient, 'listLifecycleEvents'> | undefined,
  methodId: string | undefined,
  methodVersion: number | null | undefined,
  lifecycleStatus: string | null | undefined,
  enabled: boolean,
) {
  return useQuery<MethodLifecycleEvent[]>({
    queryKey: methodQueryKeys.lifecycleEvents(methodId ?? '', methodVersion, lifecycleStatus),
    queryFn: () => api!.listLifecycleEvents(methodId!),
    enabled: enabled && Boolean(api && methodId),
    staleTime: 0,
  });
}

export function useMethodArchivePreviewQuery<TSession extends string>(
  methodId: string,
  checkSession: (id: string) => Promise<TSession>,
  getPreview: MethodApiClient['getMethodArchivePreview'],
) {
  return useQuery<{ session: TSession; data?: MethodArchivePreview }>({
    queryKey: methodQueryKeys.archivePreview(methodId),
    queryFn: async () => {
      const session = await checkSession(methodId);
      return session === 'clean' ? { session, data: await getPreview(methodId) } : { session };
    },
    retry: false,
    refetchOnMount: 'always',
    refetchOnReconnect: false,
    refetchOnWindowFocus: false,
    staleTime: Infinity,
    gcTime: 0,
  });
}

export function useReferenceScanProfileQuery(
  api: Pick<MethodApiClient, 'getReferenceScanProfile'>,
  instrumentModel: string | undefined,
  enabled: boolean,
) {
  return useQuery<ReferenceScanProfile>({
    queryKey: methodQueryKeys.referenceScanProfile(instrumentModel ?? ''),
    queryFn: () => api.getReferenceScanProfile(instrumentModel!),
    enabled: enabled && Boolean(instrumentModel),
    staleTime: Infinity,
  });
}
