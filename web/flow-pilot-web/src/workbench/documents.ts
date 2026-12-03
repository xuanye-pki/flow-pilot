import { createStore } from 'zustand/vanilla';

export interface DocumentDescriptor {
  readonly key: string;
}

interface DocumentState<TDocument extends DocumentDescriptor> {
  documents: TDocument[];
  active: TDocument;
  open(document: TDocument): void;
  close(key: string): void;
}

export function createDocumentStore<TDocument extends DocumentDescriptor>(initial: TDocument) {
  return createStore<DocumentState<TDocument>>()((set) => ({
    documents: [initial],
    active: initial,
    open: (document) => set(({ documents }) => {
      const existing = documents.find((item) => item.key === document.key);
      return existing ? { active: existing } : { documents: [...documents, document], active: document };
    }),
    close: (key) => set(({ documents, active }) => {
      const index = documents.findIndex((item) => item.key === key);
      if (index < 0) return {};
      const remaining = documents.filter((item) => item.key !== key);
      if (remaining.length === 0) remaining.push(initial);
      return {
        documents: remaining,
        active: active.key === key ? remaining[Math.min(index, remaining.length - 1)] : active,
      };
    }),
  }));
}
