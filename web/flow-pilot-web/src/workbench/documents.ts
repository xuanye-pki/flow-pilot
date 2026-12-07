import { createStore } from 'zustand/vanilla';

export interface DocumentDescriptor {
  readonly key: string;
}

interface DocumentState<TDocument extends DocumentDescriptor> {
  documents: TDocument[];
  active: TDocument;
  pinnedKeys: readonly string[];
  open(document: TDocument): void;
  close(key: string): void;
  togglePin(key: string): void;
}

export function createDocumentStore<TDocument extends DocumentDescriptor>(initial: TDocument) {
  return createStore<DocumentState<TDocument>>()((set) => ({
    documents: [initial],
    active: initial,
    pinnedKeys: [],
    open: (document) => set(({ documents }) => {
      const existing = documents.find((item) => item.key === document.key);
      return existing ? { active: existing } : { documents: [...documents, document], active: document };
    }),
    close: (key) => set(({ documents, active, pinnedKeys }) => {
      const index = documents.findIndex((item) => item.key === key);
      if (index < 0) return {};
      const remaining = documents.filter((item) => item.key !== key);
      if (remaining.length === 0) remaining.push(initial);
      return {
        documents: remaining,
        active: active.key === key ? remaining[Math.min(index, remaining.length - 1)] : active,
        pinnedKeys: pinnedKeys.filter((pinnedKey) => pinnedKey !== key),
      };
    }),
    togglePin: (key) => set(({ documents, pinnedKeys }) => {
      if (!documents.some((item) => item.key === key)) return {};
      return {
        pinnedKeys: pinnedKeys.includes(key)
          ? pinnedKeys.filter((pinnedKey) => pinnedKey !== key)
          : [...pinnedKeys, key],
      };
    }),
  }));
}
