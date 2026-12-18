const key = 'flow-pilot-method-folder-destinations';
export type FolderId = string | null;

export function readRecentFolders(): FolderId[] {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(key) ?? '[]');
    return Array.isArray(saved) ? saved.filter((id): id is FolderId => id === null || typeof id === 'string').slice(0, 5) : [];
  } catch {
    return [];
  }
}

export function rememberFolder(id: FolderId) {
  try {
    localStorage.setItem(key, JSON.stringify([id, ...readRecentFolders().filter((old) => old !== id)].slice(0, 5)));
  } catch {
    // Persisting a preference is not part of the server mutation.
  }
}

const favoriteKey = 'flow-pilot-method-favorites';

export function readFavoriteMethods(): string[] {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(favoriteKey) ?? '[]');
    return Array.isArray(saved) ? saved.filter((id): id is string => typeof id === 'string') : [];
  } catch {
    return [];
  }
}

export function writeFavoriteMethods(ids: string[]) {
  try {
    localStorage.setItem(favoriteKey, JSON.stringify(ids));
  } catch {
    // The current session can still use its favorites.
  }
}
