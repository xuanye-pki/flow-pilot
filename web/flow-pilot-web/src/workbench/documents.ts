import { createStore } from 'zustand/vanilla';

export interface DocumentDescriptor {
  readonly key: string;
  readonly title?: string;
  readonly dirty?: boolean;
  readonly readOnly?: boolean;
}

interface DocumentState<TDocument extends DocumentDescriptor> {
  documents: TDocument[];
  active: TDocument;
  pinnedKeys: readonly string[];
  open(document: TDocument): void;
  close(key: string): void;
  togglePin(key: string): void;
  updateTitle(key: string, title: string): void;
  setDirty(key: string, dirty: boolean): void;
}

function patchDocument<TDocument extends DocumentDescriptor>(
  documents: TDocument[],
  active: TDocument,
  key: string,
  patch: Partial<Pick<DocumentDescriptor, 'title' | 'dirty'>>,
): Partial<DocumentState<TDocument>> {
  const index = documents.findIndex((item) => item.key === key);
  if (index < 0) return {};
  const target = documents[index];
  const nextTitle = patch.title !== undefined ? patch.title : target.title;
  const nextDirty = patch.dirty !== undefined ? patch.dirty : target.dirty;
  if (nextTitle === target.title && nextDirty === target.dirty) return {};
  const updated = { ...target, ...patch } as TDocument;
  const nextDocs = documents.map((item, i) => (i === index ? updated : item));
  return {
    documents: nextDocs,
    active: active.key === key ? updated : active,
  };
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
    updateTitle: (key, title) => set(({ documents, active }) =>
      patchDocument(documents, active, key, { title })),
    setDirty: (key, dirty) => set(({ documents, active }) =>
      patchDocument(documents, active, key, { dirty })),
  }));
}
