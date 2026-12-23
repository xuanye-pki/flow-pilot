import { act, fireEvent, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { createWorkflowDocument } from '../features/workflows/designer/workflowDocument';
import { spacing } from '../shared/tokens/designTokens';
import { createDocumentStore } from '../workbench/documents';
import { useDocumentSessions, type DocumentSession } from '../workbench/sessions/useDocumentSessions';
import { WorkbenchTabStrip, type TabStripDocument } from './WorkbenchTabStrip';

const sampleDocs: TabStripDocument[] = [
  { key: 'doc-1', title: '独立测量' },
  { key: 'doc-2', title: '采集历史' },
  { key: 'doc-3', title: '仪器管理' },
  { key: 'doc-4', title: '工作流设计器' },
];

function Harness({ initialPinned = [] }: { initialPinned?: string[] }) {
  const [docs, setDocs] = useState(sampleDocs);
  const [activeKey, setActiveKey] = useState('doc-1');
  const [pinnedKeys, setPinnedKeys] = useState<string[]>(initialPinned);

  return (
    <WorkbenchTabStrip
      documents={docs}
      activeKey={activeKey}
      pinnedKeys={pinnedKeys}
      onActivate={(doc) => setActiveKey(doc.key)}
      onClose={(doc) => {
        setDocs((prev) => prev.filter((d) => d.key !== doc.key));
        setPinnedKeys((prev) => prev.filter((k) => k !== doc.key));
        if (activeKey === doc.key) {
          const remaining = docs.filter((d) => d.key !== doc.key);
          if (remaining[0]) setActiveKey(remaining[0].key);
        }
      }}
      onTogglePin={(key) => {
        setPinnedKeys((prev) => (prev.includes(key) ? prev.filter((k) => k !== key) : [...prev, key]));
      }}
      onCloseOthers={(keepKey) => {
        setDocs((prev) => prev.filter((d) => d.key === keepKey || pinnedKeys.includes(d.key)));
      }}
    />
  );
}

describe('WorkbenchTabStrip', () => {
  it('hides overflow scroll buttons when fitting, constrains pinned strip only when unpinned tabs exist, and supports keyboard navigation', async () => {
    const user = userEvent.setup();
    const { container } = render(<Harness initialPinned={['doc-3']} />);

    expect(screen.queryByRole('button', { name: 'Scroll tabs left' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Scroll tabs right' })).not.toBeInTheDocument();
    expect(container.querySelector('.wb-tabs-pinned')).toHaveAttribute('data-sole', 'false');

    const tabs = within(screen.getByRole('tablist', { name: 'Workbench documents' })).getAllByRole('tab');
    expect(tabs.map((tab) => tab.textContent)).toEqual(['仪器管理', '独立测量', '采集历史', '工作流设计器']);

    const first = screen.getByRole('tab', { name: '仪器管理' });
    first.focus();
    fireEvent.keyDown(first, { key: 'ArrowRight' });
    expect(screen.getByRole('tab', { name: '独立测量' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tab', { name: '独立测量' })).toHaveFocus();

    fireEvent.keyDown(screen.getByRole('tab', { name: '独立测量' }), { key: 'End' });
    expect(screen.getByRole('tab', { name: '工作流设计器' })).toHaveAttribute('aria-selected', 'true');

    fireEvent.keyDown(screen.getByRole('tab', { name: '工作流设计器' }), { key: 'Home' });
    expect(screen.getByRole('tab', { name: '仪器管理' })).toHaveAttribute('aria-selected', 'true');

    await user.click(screen.getByRole('button', { name: 'All open tabs' }));
    const popover = screen.getByRole('dialog', { name: 'All open tabs' });
    const popoverStyles = getComputedStyle(popover);
    expect(popoverStyles.getPropertyValue('--wb-tab-action')).toBe(`${spacing.documentTab.iconButtonSize}px`);
    expect(popoverStyles.getPropertyValue('--wb-space-xs')).toBe(`${spacing.xs}px`);
    expect(popoverStyles.getPropertyValue('--wb-space-sm')).toBe(`${spacing.sm}px`);

    for (const key of ['doc-1', 'doc-2', 'doc-4']) {
      const title = sampleDocs.find((d) => d.key === key)!.title;
      await user.click(within(popover).getByRole('button', { name: `Pin ${title}` }));
    }
    expect(container.querySelector('.wb-tabs-pinned')).toHaveAttribute('data-sole', 'true');
  });

  it('keeps focus on the moved tab when unpinning via keyboard Space and continues arrow navigation', async () => {
    const user = userEvent.setup();
    render(<Harness initialPinned={['doc-3']} />);

    const unpinBtn = screen.getByRole('button', { name: 'Unpin 仪器管理' });
    unpinBtn.focus();
    await user.keyboard(' ');

    const movedTab = screen.getByRole('tab', { name: '仪器管理' });
    expect(movedTab.closest('.wb-tab')).toHaveAttribute('data-pinned', 'false');
    expect(movedTab).toHaveFocus();

    fireEvent.keyDown(movedTab, { key: 'ArrowRight' });
    expect(screen.getByRole('tab', { name: '工作流设计器' })).toHaveFocus();
    expect(screen.getByRole('tab', { name: '工作流设计器' })).toHaveAttribute('aria-selected', 'true');
  });

  it('shows overflow arrows when scrollWidth exceeds clientWidth, respects prefers-reduced-motion, and scrolls via buttons and wheel', () => {
    const originalMatchMedia = window.matchMedia;
    let reduceMotion = false;
    window.matchMedia = vi.fn().mockImplementation((query: string) => ({
      matches: query === '(prefers-reduced-motion: reduce)' ? reduceMotion : false,
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn(),
    }));

    try {
      const { container } = render(
        <WorkbenchTabStrip
          documents={sampleDocs}
          activeKey="doc-1"
          pinnedKeys={[]}
          onActivate={vi.fn()}
          onClose={vi.fn()}
          onTogglePin={vi.fn()}
          onCloseOthers={vi.fn()}
        />,
      );

      const track = container.querySelector('.wb-tabs-track') as HTMLDivElement;
      let scrollLeftValue = 0;
      Object.defineProperty(track, 'clientWidth', { configurable: true, value: 300 });
      Object.defineProperty(track, 'scrollWidth', { configurable: true, value: 780 });
      Object.defineProperty(track, 'scrollLeft', {
        configurable: true,
        get: () => scrollLeftValue,
        set: (value: number) => {
          scrollLeftValue = Math.max(0, Math.min(480, value));
        },
      });
      const scrollByMock = vi.fn((options?: ScrollToOptions | number) => {
        const left = typeof options === 'number' ? options : (options?.left ?? 0);
        track.scrollLeft += left;
      });
      track.scrollBy = scrollByMock as unknown as typeof track.scrollBy;

      act(() => {
        window.dispatchEvent(new Event('resize'));
      });

      const leftBtn = screen.getByRole('button', { name: 'Scroll tabs left' });
      const rightBtn = screen.getByRole('button', { name: 'Scroll tabs right' });
      expect(leftBtn).toBeDisabled();
      expect(rightBtn).toBeEnabled();

      fireEvent.click(rightBtn);
      expect(scrollByMock).toHaveBeenLastCalledWith({ left: 220, behavior: 'smooth' });
      expect(scrollLeftValue).toBe(220);
      expect(leftBtn).toBeEnabled();

      reduceMotion = true;
      fireEvent.click(rightBtn);
      expect(scrollByMock).toHaveBeenLastCalledWith({ left: 220, behavior: 'auto' });
      expect(scrollLeftValue).toBe(440);

      fireEvent.wheel(track, { deltaY: -100 });
      expect(scrollLeftValue).toBe(340);

      fireEvent.click(leftBtn);
      expect(scrollByMock).toHaveBeenLastCalledWith({ left: -220, behavior: 'auto' });
      expect(scrollLeftValue).toBe(120);

      // Widening back within the 52px arrow footprint must clear overflowing without keeping arrows mounted.
      Object.defineProperty(track, 'clientWidth', { configurable: true, value: 740 });
      act(() => {
        window.dispatchEvent(new Event('resize'));
      });
      expect(screen.queryByRole('button', { name: 'Scroll tabs left' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Scroll tabs right' })).not.toBeInTheDocument();
      expect(scrollLeftValue).toBe(0);
    } finally {
      window.matchMedia = originalMatchMedia;
    }
  });

  it('operates pin and close buttons in the open-documents popover via keyboard only and unpins via context menu', async () => {
    const user = userEvent.setup();
    render(<Harness />);

    const menuTrigger = screen.getByRole('button', { name: 'All open tabs' });
    menuTrigger.focus();
    await user.keyboard('{Enter}');

    const popover = screen.getByRole('dialog', { name: 'All open tabs' });
    const pinHistoryBtn = within(popover).getByRole('button', { name: 'Pin 采集历史' });
    for (let step = 0; step < 10 && document.activeElement !== pinHistoryBtn; step += 1) {
      await user.tab();
      expect(popover).toBeInTheDocument();
    }
    expect(pinHistoryBtn).toHaveFocus();

    await user.keyboard('{Enter}');
    expect(screen.getByRole('tab', { name: '采集历史', hidden: true }).closest('.wb-tab')).toHaveAttribute('data-pinned', 'true');
    expect(screen.queryByRole('button', { name: 'Close 采集历史', hidden: true })).not.toBeInTheDocument();

    const closeWorkflowBtn = within(popover).getByRole('button', { name: 'Close 工作流设计器 from list' });
    for (let step = 0; step < 15 && document.activeElement !== closeWorkflowBtn; step += 1) {
      await user.tab();
      expect(popover).toBeInTheDocument();
    }
    expect(closeWorkflowBtn).toHaveFocus();

    await user.keyboard('{Enter}');
    expect(screen.queryByRole('tab', { name: '工作流设计器', hidden: true })).not.toBeInTheDocument();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'All open tabs' })).not.toBeInTheDocument());

    fireEvent.contextMenu(screen.getByRole('tab', { name: '采集历史' }), { clientX: 50, clientY: 20 });
    const unpinMenuItem = await screen.findByRole('menuitem', { name: 'Unpin tab' });
    unpinMenuItem.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Close 采集历史' })).toBeInTheDocument();
    const unpinnedTab = screen.getByRole('tab', { name: '采集历史' });
    expect(unpinnedTab).toHaveFocus();
    fireEvent.keyDown(unpinnedTab, { key: 'ArrowRight' });
    expect(screen.getByRole('tab', { name: '仪器管理' })).toHaveFocus();
  });

  it('scrolls the active tab back into view when re-selected from the open-documents popover', async () => {
    const user = userEvent.setup();
    render(<Harness />);

    const activeWrapper = screen.getByRole('tab', { name: '独立测量' }).closest('.wb-tab') as HTMLElement;
    const scrollIntoViewMock = vi.fn();
    activeWrapper.scrollIntoView = scrollIntoViewMock;

    await user.click(screen.getByRole('button', { name: 'All open tabs' }));
    const popover = screen.getByRole('dialog', { name: 'All open tabs' });
    await user.click(within(popover).getByRole('button', { name: '独立测量' }));

    expect(scrollIntoViewMock).toHaveBeenCalledWith({
      behavior: 'smooth',
      block: 'nearest',
      inline: 'nearest',
    });
  });

  it('aborts batch close on cancellation and resumes after discarding the workflow draft', async () => {
    const workflow = createWorkflowDocument();
    workflow.store.setState({ title: '未保存流程' });
    const keep = { key: 'measurement', title: '独立测量' };
    const dirty = { key: 'workflow-designer', title: '工作流设计器', session: workflow.session };
    const clean = { key: 'history', title: '采集历史' };
    const pinned = { key: 'instruments', title: '仪器管理' };
    const store = createDocumentStore<typeof keep & { session?: DocumentSession }>(keep);
    store.getState().open(dirty);
    store.getState().open(clean);
    store.getState().open(pinned);
    store.getState().togglePin(pinned.key);
    store.getState().open(keep);
    const { result } = renderHook(() => useDocumentSessions(store));

    await act(() => result.current.requestCloseOthers(keep.key));
    expect(result.current.closeTarget?.key).toBe(dirty.key);
    act(() => result.current.cancelClose());
    expect(result.current.closeTarget).toBeNull();
    expect(store.getState().documents).toEqual([keep, dirty, clean, pinned]);

    await act(() => result.current.requestCloseOthers(keep.key));
    await act(() => result.current.finishClose(false));
    expect(result.current.closeTarget).toBeNull();
    expect(store.getState().documents).toEqual([keep, pinned]);
    expect(store.getState().active).toBe(keep);
  });

  it('skips busy saving documents without halting subsequent clean closures and reports skipped titles', async () => {
    const releaseClean = vi.fn();
    const makeSession = (closeState: 'clean' | 'dirty' | 'saving', onRelease = vi.fn()): DocumentSession => ({
      commitPendingEdit: () => undefined,
      closeState: () => closeState,
      save: async () => true,
      release: onRelease,
    });

    const keepDoc = { key: 'keep', title: '保留文档', session: makeSession('clean') };
    const busyDoc = { key: 'busy', title: '正在保存的工作流', session: makeSession('saving') };
    const cleanDoc = { key: 'clean-after', title: '后续干净文档', session: makeSession('clean', releaseClean) };

    const store = createDocumentStore(keepDoc);
    store.getState().open(busyDoc);
    store.getState().open(cleanDoc);
    store.getState().open(keepDoc);

    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });

    expect(releaseClean).toHaveBeenCalledTimes(1);
    expect(store.getState().documents.map((doc) => doc.key)).toEqual(['keep', 'busy']);
    expect(store.getState().active.key).toBe('keep');
    expect(result.current.batchNotice).toBe('Skipped documents currently being processed: 正在保存的工作流');

    act(() => {
      result.current.clearBatchNotice();
    });
    expect(result.current.batchNotice).toBeNull();
  });

  it('commits pending edits on an active pinned document before batch closing switches to keepKey', async () => {
    const events: string[] = [];
    const pinnedSession: DocumentSession = {
      commitPendingEdit: async () => {
        await Promise.resolve();
        events.push('commit-pinned');
      },
      closeState: () => 'clean',
      save: async () => true,
      release: vi.fn(),
    };
    const cleanSession: DocumentSession = {
      commitPendingEdit: () => undefined,
      closeState: () => 'clean',
      save: async () => true,
      release: () => { events.push('release-other'); },
    };
    const keepSession: DocumentSession = {
      commitPendingEdit: () => undefined,
      closeState: () => 'clean',
      save: async () => true,
      release: vi.fn(),
    };

    const pinnedDoc = { key: 'pinned', title: '固定样品表', session: pinnedSession };
    const otherDoc = { key: 'other', title: '其他文档', session: cleanSession };
    const keepDoc = { key: 'keep', title: '工作流设计器', session: keepSession };

    const store = createDocumentStore(pinnedDoc);
    store.getState().open(otherDoc);
    store.getState().open(keepDoc);
    store.getState().togglePin('pinned');
    store.getState().open(pinnedDoc);

    const unsubscribe = store.subscribe((state) => {
      if (state.active.key === 'keep') events.push('activated-keep');
    });

    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });
    unsubscribe();

    expect(events).toEqual(['release-other', 'commit-pinned', 'activated-keep']);
    expect(store.getState().documents.map((doc) => doc.key)).toEqual(['pinned', 'keep']);
    expect(store.getState().active.key).toBe('keep');
  });

  it('surfaces busy notice on single close of a saving document and on batch abort after skipping busy documents', async () => {
    let allowSave = false;
    const makeSession = (closeState: 'clean' | 'dirty' | 'saving'): DocumentSession => ({
      commitPendingEdit: () => undefined,
      closeState: () => closeState,
      save: async () => allowSave,
      release: vi.fn(),
    });

    const keepDoc = { key: 'keep', title: '保留文档', session: makeSession('clean') };
    const busyDoc = { key: 'busy', title: '正在保存的工作流', session: makeSession('saving') };
    const dirtyDoc = { key: 'dirty', title: '未保存样品', session: makeSession('dirty') };

    const store = createDocumentStore(keepDoc);
    store.getState().open(busyDoc);
    store.getState().open(dirtyDoc);
    store.getState().open(keepDoc);

    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => {
      await result.current.requestClose(busyDoc);
    });
    expect(store.getState().documents.map((doc) => doc.key)).toContain('busy');
    expect(result.current.batchNotice).toBe('Cannot close document currently being processed: 正在保存的工作流');

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });
    expect(result.current.closeTarget?.key).toBe('dirty');

    act(() => {
      result.current.cancelClose();
    });
    expect(result.current.batchNotice).toBe('Skipped documents currently being processed: 正在保存的工作流');

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });
    allowSave = false;
    await act(async () => {
      await result.current.finishClose(true);
    });
    expect(store.getState().documents.map((doc) => doc.key)).toEqual(['keep', 'busy', 'dirty']);
    expect(result.current.batchNotice).toBe('Skipped documents currently being processed: 正在保存的工作流');
  });

  it('settles only the current inline edit before choosing a tab or checking whether a close is clean', async () => {
    let pending = false;
    let dirty = false;
    const commitA = vi.fn(() => {
      if (pending) dirty = true;
      pending = false;
      return undefined;
    });
    const commitB = vi.fn();
    const sessionA: DocumentSession = {
      commitPendingEdit: commitA,
      closeState: () => dirty ? 'dirty' : 'clean',
      save: async () => true,
      release: vi.fn(),
    };
    const sessionB: DocumentSession = { ...sessionA, commitPendingEdit: commitB };
    const a = { key: 'a', title: 'A', session: sessionA };
    const b = { key: 'b', title: 'B', session: sessionB };
    const store = createDocumentStore(a);
    const { result } = renderHook(() => useDocumentSessions(store));

    pending = true;
    act(() => result.current.activate(b));
    expect(dirty).toBe(true);
    expect(store.getState().active).toBe(b);
    expect(commitA).toHaveBeenCalledTimes(1);
    expect(commitB).not.toHaveBeenCalled();

    act(() => result.current.activate(a));
    dirty = false;
    pending = true;
    await act(() => result.current.requestClose(a));
    expect(pending).toBe(false);
    expect(result.current.closeTarget?.key).toBe(a.key);
    expect(store.getState().documents).toEqual([a, b]);
  });

  it('protects new working edits when save and close persists an earlier snapshot', async () => {
    let state: ReturnType<DocumentSession['closeState']> = 'dirty';
    let completeSave!: (saved: boolean) => void;
    const pending = new Promise<boolean>((resolve) => { completeSave = resolve; });
    const release = vi.fn();
    const session: DocumentSession = {
      commitPendingEdit: () => undefined,
      closeState: () => state,
      save: vi.fn(() => {
        state = 'saving';
        return pending;
      }),
      release,
    };
    type Doc = { key: string; title: string; session?: DocumentSession };
    const keep: Doc = { key: 'keep', title: '保留文档' };
    const target: Doc = { key: 'method:a', title: '方法甲', session };
    const other: Doc = { key: 'method:b', title: '方法乙' };
    const store = createDocumentStore(keep);
    store.getState().open(target);
    store.getState().open(other);
    const { result } = renderHook(() => useDocumentSessions(store));

    await act(() => result.current.requestCloseOthers(keep.key));
    expect(result.current.closeTarget?.key).toBe(target.key);
    let close!: Promise<void>;
    act(() => { close = result.current.finishClose(true); });
    expect(result.current.savingOnClose).toBe(true);

    // A completion and its current working copy are separate concerns.
    await act(async () => {
      state = 'dirty';
      completeSave(true);
      await close;
    });
    expect(result.current.closeTarget).toBeNull();
    expect(store.getState().active.key).toBe(target.key);
    expect(store.getState().documents).toEqual([keep, target, other]);
    expect(release).not.toHaveBeenCalled();
  });

  it('reactivates a tab with a resolvable edit rather than silently closing or saving it', async () => {
    const release = vi.fn();
    const save = vi.fn();
    const session: DocumentSession = { closeState: () => 'resolve-edit', commitPendingEdit: vi.fn(), release, save };
    const home = { key: 'home', title: '首页' };
    const pending = { key: 'format', title: '待应用格式的方法', session };
    const store = createDocumentStore<typeof home & { session?: DocumentSession }>(home);
    store.getState().open(pending);
    store.getState().open(home);
    const { result } = renderHook(() => useDocumentSessions(store));

    await act(async () => result.current.requestClose(pending));
    expect(store.getState().active.key).toBe('format');
    expect(result.current.closeTarget).toBeNull();
    expect(result.current.batchNotice).toContain('Apply or cancel edits in');
    expect(store.getState().documents).toContainEqual(pending);
    expect(release).not.toHaveBeenCalled();
    expect(save).not.toHaveBeenCalled();

    store.getState().open(home);
    await act(async () => result.current.requestCloseOthers(home.key));
    expect(store.getState().active.key).toBe('format');
    expect(store.getState().documents).toContainEqual(pending);
    expect(release).not.toHaveBeenCalled();
  });

  it('does not confirm an older discard when the document now has a resolvable edit', async () => {
    const release = vi.fn();
    const save = vi.fn();
    let closeState: ReturnType<DocumentSession['closeState']> = 'dirty';
    const session: DocumentSession = { closeState: () => closeState, commitPendingEdit: vi.fn(), release, save };
    const home = { key: 'home', title: '首页' };
    const pending = { key: 'method-edit', title: '方法', session };
    const store = createDocumentStore<typeof home & { session?: DocumentSession }>(home);
    store.getState().open(pending);
    const { result } = renderHook(() => useDocumentSessions(store));
    await act(async () => result.current.requestClose(pending));
    expect(result.current.closeTarget).toEqual(pending);
    closeState = 'resolve-edit';
    await act(async () => result.current.finishClose(false));
    expect(result.current.closeTarget).toBeNull();
    expect(result.current.batchNotice).toContain('Apply or cancel edits in');
    expect(store.getState().documents).toContainEqual(pending);
    expect(release).not.toHaveBeenCalled();
    expect(save).not.toHaveBeenCalled();
  });

  it('updates document title and dirty state in createDocumentStore and renders dirty dot and readOnly indicator in WorkbenchTabStrip', () => {
    const store = createDocumentStore<{ key: string; title: string; dirty?: boolean; readOnly?: boolean }>({
      key: 'method:1',
      title: '未命名方法',
      dirty: false,
    });

    store.getState().updateTitle('method:1', 'UV-Vis 基准方法');
    store.getState().setDirty('method:1', true);
    expect(store.getState().active.title).toBe('UV-Vis 基准方法');
    expect(store.getState().active.dirty).toBe(true);
    expect(store.getState().documents[0].title).toBe('UV-Vis 基准方法');

    render(
      <WorkbenchTabStrip
        documents={[
          { key: 'method:1', title: 'UV-Vis 基准方法', dirty: true },
          { key: 'method-revision:1', title: 'UV-Vis 基准方法 · V1', readOnly: true },
        ]}
        activeKey="method:1"
        pinnedKeys={[]}
        onActivate={vi.fn()}
        onClose={vi.fn()}
        onTogglePin={vi.fn()}
        onCloseOthers={vi.fn()}
      />,
    );

    const editableTab = screen.getByRole('tab', { name: 'UV-Vis 基准方法' });
    const editableWrapper = editableTab.closest('.wb-tab') as HTMLElement;
    expect(editableWrapper).toHaveAttribute('data-dirty', 'true');
    expect(editableWrapper.querySelector('.wb-tab-dirty')).toBeInTheDocument();

    const readOnlyTab = screen.getByRole('tab', { name: 'UV-Vis 基准方法 · V1' });
    const readOnlyWrapper = readOnlyTab.closest('.wb-tab') as HTMLElement;
    expect(readOnlyWrapper).toHaveAttribute('data-readonly', 'true');
    expect(readOnlyWrapper.querySelector('.wb-tab-readonly')).toBeInTheDocument();
    expect(readOnlyTab.textContent).toBe('UV-Vis 基准方法 · V1');
  });
});
