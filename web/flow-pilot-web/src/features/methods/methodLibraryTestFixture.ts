import { vi } from 'vitest';
import type { MethodApiClient, MethodLibraryQuery, WavelengthScanMethodSummary } from './methodApi';

// Frontend fixtures substitute the HTTP boundary. SQL filtering and owner separation are tested on PostgreSQL.
export function mockPagedMethodLibrary(api: MethodApiClient, modelFor: (row: WavelengthScanMethodSummary) => string,
  canFavorite = true) {
  const favorites = new Set<string>();
  api.browseLibrary = vi.fn(async (query: MethodLibraryQuery) => {
    const allRows = await api.list();
    const queriedRows = query.Query ? await api.list(query.Query) : allRows;
    const scope = new Set([query.FolderId ?? null]);
    if (query.IncludeDescendants) {
      const folders = await api.listFolders?.() ?? [];
      for (const id of scope) {
        for (const folder of folders) if (folder.parentFolderId === id) scope.add(folder.folderId);
      }
    }
    const matching = queriedRows.filter(row =>
      (!query.FolderOnly || scope.has(row.folderId ?? null)) &&
      (!query.MethodType || query.MethodType === row.methodType) &&
      (!query.LifecycleStatus || query.LifecycleStatus === (row.lifecycleStatus ?? 'draft')) &&
      (!query.FavoritesOnly || (canFavorite && favorites.has(row.methodId))));
    const counts = new Map<string | null, { folderId: string | null; methodCount: number; favoriteCount: number }>();
    for (const row of allRows) {
      const folderId = row.folderId ?? null;
      const count = counts.get(folderId) ?? { folderId, methodCount: 0, favoriteCount: 0 };
      count.methodCount++;
      if (canFavorite && favorites.has(row.methodId)) count.favoriteCount++;
      counts.set(folderId, count);
    }
    const size = query.PageSize ?? 25;
    const start = (query.Page ?? 0) * size;
    return {
      totalCount: matching.length, canFavorite, folderCounts: [...counts.values()],
      items: matching.sort((a, b) => a.name.localeCompare(b.name)).slice(start, start + size)
        .map(method => ({ method, instrumentModel: modelFor(method), isFavorite: canFavorite && favorites.has(method.methodId) })),
    };
  });
  api.setFavorite = vi.fn(async (id: string, isFavorite: boolean) => {
    if (!canFavorite) throw new Error('Fixture is anonymous.');
    if (isFavorite) favorites.add(id);
    else favorites.delete(id);
  });
}
