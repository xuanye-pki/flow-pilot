import { readStorageJson, writeStorageJson } from '../../../infrastructure/storage/browserStorage';

const key = 'flow-pilot-method-folder-destinations';
export type FolderId = string | null;

export function readRecentFolders(): FolderId[] {
  const saved = readStorageJson<unknown>('local', key);
  return Array.isArray(saved) ? saved.filter((id): id is FolderId => id === null || typeof id === 'string').slice(0, 5) : [];
}

export function rememberFolder(id: FolderId) {
  // Persisting a preference is not part of the server mutation.
  writeStorageJson('local', key, [id, ...readRecentFolders().filter((old) => old !== id)].slice(0, 5));
}
