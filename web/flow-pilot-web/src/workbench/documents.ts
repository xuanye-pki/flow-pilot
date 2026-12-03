import { createStore } from 'zustand/vanilla';

export type ToolDocument = 'measurement' | 'instruments' | 'history' | 'recovery';
export type WorkbenchDocument =
  | { kind: ToolDocument }
  | { kind: 'acquisition'; acquisitionId: string; title: string }
  | { kind: 'mock'; taskId: string };

export const documentKey = (document: WorkbenchDocument) => {
  if (document.kind === 'acquisition') return `acquisition:${document.acquisitionId}`;
  if (document.kind === 'mock') return `mock:${document.taskId}`;
  return document.kind;
};

interface DocumentState {
  documents: WorkbenchDocument[];
  active: WorkbenchDocument;
  open(document: WorkbenchDocument): void;
  close(key: string): void;
}

export function createDocumentStore(initial: WorkbenchDocument = { kind: 'measurement' }) {
  return createStore<DocumentState>()((set) => ({
    documents: [initial],
    active: initial,
    open: (document) => set(({ documents }) => {
      const existing = documents.find((item) => documentKey(item) === documentKey(document));
      return existing ? { active: existing } : { documents: [...documents, document], active: document };
    }),
    close: (key) => set(({ documents, active }) => {
      const index = documents.findIndex((item) => documentKey(item) === key);
      if (index < 0) return {};
      const remaining = documents.filter((item) => documentKey(item) !== key);
      if (remaining.length === 0) remaining.push(initial);
      return {
        documents: remaining,
        active: documentKey(active) === key ? remaining[Math.min(index, remaining.length - 1)] : active,
      };
    }),
  }));
}
