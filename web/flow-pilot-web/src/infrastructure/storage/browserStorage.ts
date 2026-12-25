export type StorageScope = 'session' | 'local';

function resolveStorage(scope: StorageScope): Storage | null {
  try {
    if (typeof window === 'undefined') {
      return null;
    }
    return scope === 'session' ? window.sessionStorage : window.localStorage;
  } catch {
    // Accessing sessionStorage/localStorage itself can throw in restricted iframes or privacy modes.
    return null;
  }
}

export function readStorageItem(scope: StorageScope, key: string): string | null {
  const storage = resolveStorage(scope);
  if (!storage) return null;
  try {
    return storage.getItem(key);
  } catch {
    return null;
  }
}

export function writeStorageItem(scope: StorageScope, key: string, value: string): boolean {
  const storage = resolveStorage(scope);
  if (!storage) return false;
  try {
    storage.setItem(key, value);
    return true;
  } catch {
    // Ignore storage quota or sandbox restrictions; callers keep in-memory state active.
    return false;
  }
}

export function removeStorageItem(scope: StorageScope, key: string): void {
  const storage = resolveStorage(scope);
  if (!storage) return;
  try {
    storage.removeItem(key);
  } catch {
    // Ignore storage restrictions.
  }
}

export function readStorageJson<T>(scope: StorageScope, key: string): T | null {
  const raw = readStorageItem(scope, key);
  if (raw === null) return null;
  try {
    return JSON.parse(raw) as T;
  } catch {
    return null;
  }
}

export function writeStorageJson(scope: StorageScope, key: string, value: unknown): boolean {
  try {
    return writeStorageItem(scope, key, JSON.stringify(value));
  } catch {
    // Ignore unserializable values.
    return false;
  }
}
