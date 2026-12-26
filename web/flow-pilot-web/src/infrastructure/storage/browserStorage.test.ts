// @vitest-environment jsdom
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
    expect(writeStorageItem(scope, 'k', 'value-1')).toBe(true);
    expect(readStorageItem(scope, 'k')).toBe('value-1');
    removeStorageItem(scope, 'k');
    expect(readStorageItem(scope, 'k')).toBeNull();
  });

  it('round-trips JSON values and returns null on corrupt JSON', () => {
    expect(writeStorageJson('session', 'json-key', { id: 'abc', count: 3 })).toBe(true);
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
    expect(writeStorageItem('session', 'k', 'v')).toBe(false);
    expect(writeStorageJson('local', 'k', { ok: true })).toBe(false);
    expect(() => removeStorageItem('local', 'k')).not.toThrow();
  });
});
