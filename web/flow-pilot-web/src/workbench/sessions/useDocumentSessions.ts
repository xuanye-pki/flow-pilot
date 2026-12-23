import { useCallback, useRef, useState } from 'react';
import { i18n } from '../../shared/i18n';
import type { createDocumentStore, DocumentDescriptor } from '../documents';

export interface DocumentSession {
  commitPendingEdit(): Promise<void> | undefined;
  closeState(): 'clean' | 'dirty' | 'saving' | 'resolve-edit';
  save(): Promise<boolean>;
  requestSaveAs?(): void;
  undo?(): void;
  redo?(): void;
  release(): void;
}

export async function saveDocumentSession(session: DocumentSession): Promise<boolean> {
  const pending = session.commitPendingEdit();
  if (pending) await pending;
  return session.save();
}

interface SessionDocument extends DocumentDescriptor {
  title?: string;
  session?: DocumentSession;
}

interface PendingCloseBatch {
  keys: string[];
  keepKey: string | null;
  skippedBusy: string[];
}

const emptyBatch: PendingCloseBatch = { keys: [], keepKey: null, skippedBusy: [] };

export function useDocumentSessions<TDocument extends SessionDocument>(
  store: ReturnType<typeof createDocumentStore<TDocument>>,
) {
  const [closeTarget, setCloseTarget] = useState<TDocument | null>(null);
  const [savingOnClose, setSavingOnClose] = useState(false);
  const [batchNotice, setBatchNotice] = useState<string | null>(null);
  const closing = useRef(false);
  const pendingBatch = useRef<PendingCloseBatch>(emptyBatch);

  const activate = useCallback((document: TDocument) => {
    const { active, open } = store.getState();
    const pending = active.key !== document.key ? active.session?.commitPendingEdit() : undefined;
    if (pending) void pending.then(() => open(document));
    else open(document);
  }, [store]);

  const clearBatchNotice = useCallback(() => setBatchNotice(null), []);

  function flushSkippedNotice(skippedBusy: readonly string[]) {
    if (skippedBusy.length > 0) {
      setBatchNotice(i18n.t('shell:sessions.skippedBusy', { names: skippedBusy.join(', ') }));
    }
  }

  function unresolvedNotice(document: TDocument, skippedBusy: readonly string[] = []) {
    const title = document.title ?? document.key;
    return skippedBusy.length
      ? i18n.t('shell:sessions.resolveEditWithSkipped', { title, names: skippedBusy.join(', ') })
      : i18n.t('shell:sessions.resolveEdit', { title });
  }

  async function switchToDocument(key: string) {
    const { documents, active } = store.getState();
    const target = documents.find((item) => item.key === key);
    if (!target || active.key === target.key) return;
    await active.session?.commitPendingEdit();
    const latest = store.getState().documents.find((item) => item.key === key);
    if (latest) store.getState().open(latest);
  }

  async function processCloseQueue(keys: string[], keepKey: string | null, initialSkippedBusy: string[] = []) {
    closing.current = true;
    const skippedBusy = [...initialSkippedBusy];
    try {
      for (let index = 0; index < keys.length; index += 1) {
        const key = keys[index];
        const { documents, pinnedKeys } = store.getState();
        if (pinnedKeys.includes(key)) continue;
        const document = documents.find((item) => item.key === key);
        if (!document) continue;

        const { session } = document;
        if (!session) {
          store.getState().close(document.key);
          continue;
        }
        await session.commitPendingEdit();
        switch (session.closeState()) {
          case 'saving':
            skippedBusy.push(document.title ?? document.key);
            continue;
          case 'resolve-edit':
            await switchToDocument(document.key);
            pendingBatch.current = emptyBatch;
            setBatchNotice(unresolvedNotice(document, skippedBusy));
            return;
          case 'dirty':
            pendingBatch.current = { keys: keys.slice(index + 1), keepKey, skippedBusy };
            await switchToDocument(document.key);
            setCloseTarget(document);
            return;
          case 'clean':
            session.release();
            store.getState().close(document.key);
        }
      }
      pendingBatch.current = emptyBatch;
      if (keepKey) {
        await switchToDocument(keepKey);
      }
      flushSkippedNotice(skippedBusy);
    } finally {
      closing.current = false;
    }
  }

  async function requestClose(document: TDocument) {
    if (closing.current || closeTarget) return;
    pendingBatch.current = emptyBatch;
    setBatchNotice(null);
    const { session } = document;
    if (!session) {
      store.getState().close(document.key);
      return;
    }

    closing.current = true;
    try {
      await session.commitPendingEdit();
      switch (session.closeState()) {
        case 'saving':
          setBatchNotice(i18n.t('shell:sessions.cannotCloseBusy', { title: document.title ?? document.key }));
          return;
        case 'resolve-edit':
          await switchToDocument(document.key);
          setBatchNotice(unresolvedNotice(document));
          return;
        case 'dirty': setCloseTarget(document); return;
        case 'clean':
          session.release();
          store.getState().close(document.key);
      }
    } finally {
      closing.current = false;
    }
  }

  async function finishClose(save: boolean) {
    const session = closeTarget?.session;
    if (!closeTarget || !session || closing.current) return;
    closing.current = true;
    setSavingOnClose(true);
    let nextBatch: PendingCloseBatch = emptyBatch;
    try {
      if (session.closeState() === 'resolve-edit') {
        setBatchNotice(unresolvedNotice(closeTarget, pendingBatch.current.skippedBusy));
        pendingBatch.current = emptyBatch;
        activate(closeTarget);
        return;
      }
      if (!save && session.closeState() === 'saving') {
        const skipped = pendingBatch.current.skippedBusy;
        const title = closeTarget.title ?? closeTarget.key;
        setBatchNotice(
          skipped.length
            ? i18n.t('shell:sessions.cannotCloseBusyWithSkipped', { title, names: skipped.join(', ') })
            : i18n.t('shell:sessions.cannotCloseBusy', { title }),
        );
        pendingBatch.current = emptyBatch;
        return;
      }
      if (save) {
        const saved = await saveDocumentSession(session);
        // A successful request only persisted its submitted snapshot. Don't close if edits
        // made during the request still belong to this session.
        if (!saved || session.closeState() !== 'clean') {
          flushSkippedNotice(pendingBatch.current.skippedBusy);
          pendingBatch.current = emptyBatch;
          activate(closeTarget);
          return;
        }
      }
      session.release();
      store.getState().close(closeTarget.key);
      nextBatch = pendingBatch.current;
      pendingBatch.current = emptyBatch;
    } finally {
      closing.current = false;
      setCloseTarget(null);
      setSavingOnClose(false);
    }
    if (nextBatch.keepKey !== null || nextBatch.keys.length > 0 || nextBatch.skippedBusy.length > 0) {
      await processCloseQueue(nextBatch.keys, nextBatch.keepKey, nextBatch.skippedBusy);
    }
  }

  function cancelClose() {
    if (!closing.current) {
      flushSkippedNotice(pendingBatch.current.skippedBusy);
      pendingBatch.current = emptyBatch;
      setCloseTarget(null);
    }
  }

  async function requestCloseOthers(keepKey: string) {
    if (closing.current || closeTarget) return;
    setBatchNotice(null);
    const { documents, pinnedKeys } = store.getState();
    const candidateKeys = documents
      .filter((document) => document.key !== keepKey && !pinnedKeys.includes(document.key))
      .map((document) => document.key);
    if (candidateKeys.length === 0) return;
    await processCloseQueue(candidateKeys, keepKey);
  }

  return {
    activate,
    requestClose,
    requestCloseOthers,
    closeTarget,
    savingOnClose,
    finishClose,
    cancelClose,
    batchNotice,
    clearBatchNotice,
  };
}
