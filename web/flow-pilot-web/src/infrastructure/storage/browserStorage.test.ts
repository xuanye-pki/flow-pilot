import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  readStorageItem,
  readStorageJson,
  removeStorageItem,
  writeStorageItem,
  writeStorageJson,
} from './browserStorage';

describe('browserStorage', () => {
  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
    vi.restoreAllMocks();
  });

  it.each(['session', 'local'] as const)('reads, writes, and removes %s storage items', (scope) => {
    expect(readStorageItem(scope, 'k')).toBeNull();
    writeStorageItem(scope, 'k', 'value-1');
    expect(readStorageItem(scope, 'k')).toBe('value-1');
    removeStorageItem(scope, 'k');
    expect(readStorageItem(scope, 'k')).toBeNull();
  });

  it('round-trips JSON values and returns null on corrupt JSON', () => {
    writeStorageJson('session', 'json-key', { id: 'abc', count: 3 });
    expect(readStorageJson<{ id: string; count: number }>('session', 'json-key')).toEqual({
      id: 'abc',
      count: 3,
    });

    sessionStorage.setItem('bad-json', '{not-json');
    expect(readStorageJson('session', 'bad-json')).toBeNull();
  });

  it('degrades safely when storage throws quota or security errors', () => {
    vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new DOMException('Blocked', 'SecurityError');
    });
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('Full', 'QuotaExceededError');
    });
    vi.spyOn(Storage.prototype, 'removeItem').mockImplementation(() => {
      throw new DOMException('Blocked', 'SecurityError');
    });

    expect(readStorageItem('session', 'k')).toBeNull();
    expect(() => writeStorageItem('session', 'k', 'v')).not.toThrow();
    expect(() => writeStorageJson('local', 'k', { ok: true })).not.toThrow();
    expect(() => removeStorageItem('local', 'k')).not.toThrow();
  });
});
