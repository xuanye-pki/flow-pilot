import { useCallback, useRef, useState } from 'react';
import type { createDocumentStore, DocumentDescriptor } from '../documents';

export interface DocumentSession {
  commitPendingEdit(): Promise<void> | undefined;
  closeState(): 'clean' | 'dirty' | 'saving';
  save(): Promise<boolean>;
  release(): void;
}

interface SessionDocument extends DocumentDescriptor {
  session?: DocumentSession;
}

export function useDocumentSessions<TDocument extends SessionDocument>(
  store: ReturnType<typeof createDocumentStore<TDocument>>,
) {
  const [closeTarget, setCloseTarget] = useState<TDocument | null>(null);
  const [savingOnClose, setSavingOnClose] = useState(false);
  const closing = useRef(false);

  const activate = useCallback((document: TDocument) => {
    const { active, open } = store.getState();
    const pending = active.key !== document.key ? active.session?.commitPendingEdit() : undefined;
    if (pending) void pending.then(() => open(document));
    else open(document);
  }, [store]);

  async function requestClose(document: TDocument) {
    if (closing.current || closeTarget) return;
    const { session } = document;
    if (!session) {
      store.getState().close(document.key);
      return;
    }

    closing.current = true;
    try {
      await session.commitPendingEdit();
      switch (session.closeState()) {
        case 'saving': return;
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
    try {
      if (save && !await session.save()) {
        activate(closeTarget);
        return;
      }
      session.release();
      store.getState().close(closeTarget.key);
    } finally {
      closing.current = false;
      setCloseTarget(null);
      setSavingOnClose(false);
    }
  }

  function cancelClose() {
    if (!closing.current) setCloseTarget(null);
  }

  return { activate, requestClose, closeTarget, savingOnClose, finishClose, cancelClose };
}
