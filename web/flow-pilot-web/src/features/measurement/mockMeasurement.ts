import type { QueryClient } from '@tanstack/react-query';
import { createStore } from 'zustand/vanilla';
import type { DocumentSession } from '../../workbench/sessions/useDocumentSessions';
import type { AcquisitionRecord, AcquisitionSpectrumResult } from './acquisitionTypes';

export const mockTaskIds = ['TASK-001', 'TASK-002'] as const;
export type MockTaskId = typeof mockTaskIds[number];

export interface MockSample {
  rowId: string;
  name: string;
  dilution: number | null;
  signal: number | null;
}

interface MockDraft { from: string; to: string; rows: MockSample[] }
interface MockSnapshot { revision: number; draft: MockDraft }

interface MockSession {
  base: MockSnapshot;
  draft: MockDraft;
  saving: boolean;
  error: string | null;
  update(update: (draft: MockDraft) => MockDraft): void;
}

export const isMockDirty = ({ draft, base }: MockSession) => draft.from !== base.draft.from || draft.to !== base.draft.to ||
  draft.rows.some((row, index) => row.name !== base.draft.rows[index].name || !Object.is(row.dilution, base.draft.rows[index].dilution));

function createMockSession(base: MockSnapshot) {
  return createStore<MockSession>()((set) => ({
    base, draft: base.draft, saving: false, error: null,
    update: (update) => set((state) => state.saving ? {} : { draft: update(state.draft), error: null }),
  }));
}

export function createMockRuntime(queryClient: QueryClient) {
  const snapshots = new Map<string, MockSnapshot>(mockTaskIds.map((taskId, index) => [taskId, {
    revision: 1,
    draft: { from: '850', to: '250', rows: [
      { rowId: `${taskId}-01`, name: index === 0 ? '吸光度参考样' : '透射参考样', dilution: 1, signal: 0.73 },
      { rowId: `${taskId}-02`, name: '空白样', dilution: 1, signal: 0.01 },
      { rowId: `${taskId}-03`, name: '待测样', dilution: null, signal: null },
    ] },
  }]));
  const sessions = new Map<string, ReturnType<typeof createMockSession>>();
  const editors = new Map<string, () => Promise<void> | undefined>();

  function registerEditor(taskId: string, commit: () => Promise<void> | undefined) {
    editors.set(taskId, commit);
    return () => { if (editors.get(taskId) === commit) editors.delete(taskId); };
  }

  function commitEditor(taskId: string) {
    return editors.get(taskId)?.();
  }

  function session(taskId: string) {
    const existing = sessions.get(taskId);
    if (existing) return existing;
    const snapshot = snapshots.get(taskId);
    if (!snapshot) throw new Error(`Unknown measurement demo: ${taskId}`);
    const created = createMockSession(snapshot);
    sessions.set(taskId, created);
    queryClient.setQueryData(['measurement-mock', taskId], snapshot);
    return created;
  }

  async function save(taskId: string) {
    await commitEditor(taskId);
    const store = session(taskId);
    const state = store.getState();
    if (state.saving) return false;
    if (!isMockDirty(state)) return true;
    const { draft, base } = state;
    const from = Number(draft.from);
    const to = Number(draft.to);
    if (!draft.from.trim() || !draft.to.trim() || ![from, to].every((nm) => Number.isFinite(nm) && nm >= 190 && nm <= 1100) || from === to) {
      store.setState({ error: '输入两个不同的波长，范围为 190–1100 nm。' });
      return false;
    }
    if (draft.rows.some((row) => !row.name.trim() || (row.dilution !== null && (!Number.isFinite(row.dilution) || row.dilution <= 0)))) {
      store.setState({ error: '样品名称不能为空，稀释倍数应为正数或留空。' });
      return false;
    }
    store.setState({ saving: true, error: null });
    await Promise.resolve();
    if (snapshots.get(taskId)?.revision !== base.revision) {
      store.setState({ saving: false, error: '版本冲突，已保留未保存的草稿。' });
      return false;
    }
    const snapshot = { revision: base.revision + 1, draft };
    snapshots.set(taskId, snapshot);
    queryClient.setQueryData(['measurement-mock', taskId], snapshot);
    store.setState({ base: snapshot, saving: false });
    return true;
  }

  function openDocumentSession(taskId: string): DocumentSession {
    session(taskId);
    return {
      commitPendingEdit: () => commitEditor(taskId),
      closeState: () => {
        const state = session(taskId).getState();
        if (state.saving) return 'saving';
        return isMockDirty(state) ? 'dirty' : 'clean';
      },
      save: () => save(taskId),
      release: () => { sessions.delete(taskId); },
    };
  }

  return { session, save, registerEditor, openDocumentSession };
}

export type MockRuntime = ReturnType<typeof createMockRuntime>;

export function mockSpectrum(taskId: string): { acquisition: AcquisitionRecord; spectrum: AcquisitionSpectrumResult } {
  const second = taskId === 'TASK-002';
  const points = Array.from({ length: 601 }, (_, index) => {
    const wavelengthNm = 250 + index;
    const peak = (center: number, width: number) => Math.exp(-(((wavelengthNm - center) / width) ** 2));
    const signalValue = 0.12 + (second ? 0.32 : 0.71) * peak(325, 49) + 0.26 * peak(495, 97) + 0.05 * peak(700, 105);
    return { wavelengthNm, signalValue };
  });
  return {
    acquisition: {
      acquisitionId: taskId, requestId: taskId, instrumentId: 'MOCK-UVVIS', operationId: null,
      sampleLabel: second ? '透射参考样 · 演示' : '吸光度参考样 · 演示',
      methodSnapshot: { startWavelengthNm: 850, endWavelengthNm: 250, intervalNm: 1, scanSpeedCode: 7,
        expectedPointCount: points.length, actionType: 'Mock', actionVersion: 1, semanticDigest: '' },
      coverageState: 'Full', receivedPointCount: points.length, expectedPointCount: points.length,
      artifactId: null, state: 'Completed', failureReason: null, version: 1, createdAtUtc: '', updatedAtUtc: '',
    },
    spectrum: { acquisitionId: taskId, artifactId: null, isPartial: false, pointCount: points.length, xUnit: 'nm', yUnit: 'A', points },
  };
}
