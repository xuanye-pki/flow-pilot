// @vitest-environment jsdom
import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createDocumentStore } from '../documents';
import { useDocumentSessions, type DocumentSession } from './useDocumentSessions';

afterEach(() => {
  cleanup();
});

describe('useDocumentSessions', () => {
  it('does not discard or close a document if a save started after the close dialog opened', async () => {
    const release = vi.fn();
    const save = vi.fn();
    let closeState: ReturnType<DocumentSession['closeState']> = 'dirty';
    const session: DocumentSession = {
      commitPendingEdit: vi.fn(),
      closeState: () => closeState,
      save,
      release,
    };
    const home = { key: 'home', title: '首页' };
    const savingDoc = { key: 'method-saving', title: '方法 A', session };
    const store = createDocumentStore<typeof home & { session?: DocumentSession }>(home);
    store.getState().open(savingDoc);
    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => result.current.requestClose(savingDoc));
    expect(result.current.closeTarget).toEqual(savingDoc);

    closeState = 'saving';
    await act(async () => result.current.finishClose(false));

    expect(result.current.closeTarget).toBeNull();
    expect(result.current.batchNotice).toBe('Cannot close document currently being processed: 方法 A');
    expect(store.getState().documents).toContainEqual(savingDoc);
    expect(release).not.toHaveBeenCalled();
    expect(save).not.toHaveBeenCalled();
  });

  it('aborts a queued batch close and preserves skipped busy titles when discard encounters an in-flight save', async () => {
    const release = vi.fn();
    let closeState: ReturnType<DocumentSession['closeState']> = 'dirty';
    const busyDoc = {
      key: 'busy',
      title: '正在保存的文档',
      session: { commitPendingEdit: vi.fn(), closeState: () => 'saving' as const, save: vi.fn(), release: vi.fn() },
    };
    const targetDoc = {
      key: 'target',
      title: '待确认方法',
      session: { commitPendingEdit: vi.fn(), closeState: () => closeState, save: vi.fn(), release },
    };
    const cleanDoc = {
      key: 'clean',
      title: '干净方法',
      session: { commitPendingEdit: vi.fn(), closeState: () => 'clean' as const, save: vi.fn(), release: vi.fn() },
    };
    const keepDoc = { key: 'keep', title: '保留文档' };
    const store = createDocumentStore<typeof keepDoc & { session?: DocumentSession }>(keepDoc);
    store.getState().open(busyDoc);
    store.getState().open(targetDoc);
    store.getState().open(cleanDoc);
    store.getState().open(keepDoc);
    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => result.current.requestCloseOthers('keep'));
    expect(result.current.closeTarget?.key).toBe('target');

    closeState = 'saving';
    await act(async () => result.current.finishClose(false));

    expect(result.current.closeTarget).toBeNull();
    expect(result.current.batchNotice).toBe('Cannot close document currently being processed: 待确认方法. Skipped documents currently being processed: 正在保存的文档');
    expect(store.getState().documents.map((doc) => doc.key)).toEqual(['keep', 'busy', 'target', 'clean']);
    expect(release).not.toHaveBeenCalled();
  });
});
