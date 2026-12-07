import { act, fireEvent, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { spacing } from '../shared/tokens/designTokens';
import { createDocumentStore } from '../workbench/documents';
import { useDocumentSessions, type DocumentSession } from '../workbench/sessions/useDocumentSessions';
import { Workbench } from './Workbench';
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

    expect(screen.queryByRole('button', { name: '向左滚动页签' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: '向右滚动页签' })).not.toBeInTheDocument();
    expect(container.querySelector('.wb-tabs-pinned')).toHaveAttribute('data-sole', 'false');

    const tabs = within(screen.getByRole('tablist', { name: '工作台文档' })).getAllByRole('tab');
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

    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    const popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    const popoverStyles = getComputedStyle(popover);
    expect(popoverStyles.getPropertyValue('--wb-tab-action')).toBe(`${spacing.documentTab.iconButtonSize}px`);
    expect(popoverStyles.getPropertyValue('--wb-space-xs')).toBe(`${spacing.xs}px`);
    expect(popoverStyles.getPropertyValue('--wb-space-sm')).toBe(`${spacing.sm}px`);

    for (const key of ['doc-1', 'doc-2', 'doc-4']) {
      const title = sampleDocs.find((d) => d.key === key)!.title;
      await user.click(within(popover).getByRole('button', { name: `固定 ${title}` }));
    }
    expect(container.querySelector('.wb-tabs-pinned')).toHaveAttribute('data-sole', 'true');
  });

  it('keeps focus on the moved tab when unpinning via keyboard Space and continues arrow navigation', async () => {
    const user = userEvent.setup();
    render(<Harness initialPinned={['doc-3']} />);

    const unpinBtn = screen.getByRole('button', { name: '取消固定 仪器管理' });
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

      const leftBtn = screen.getByRole('button', { name: '向左滚动页签' });
      const rightBtn = screen.getByRole('button', { name: '向右滚动页签' });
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
      expect(screen.queryByRole('button', { name: '向左滚动页签' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: '向右滚动页签' })).not.toBeInTheDocument();
      expect(scrollLeftValue).toBe(0);
    } finally {
      window.matchMedia = originalMatchMedia;
    }
  });

  it('operates pin and close buttons in the open-documents popover via keyboard only and unpins via context menu', async () => {
    const user = userEvent.setup();
    render(<Harness />);

    const menuTrigger = screen.getByRole('button', { name: '所有已打开页签' });
    menuTrigger.focus();
    await user.keyboard('{Enter}');

    const popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    const pinHistoryBtn = within(popover).getByRole('button', { name: '固定 采集历史' });
    for (let step = 0; step < 10 && document.activeElement !== pinHistoryBtn; step += 1) {
      await user.tab();
      expect(popover).toBeInTheDocument();
    }
    expect(pinHistoryBtn).toHaveFocus();

    await user.keyboard('{Enter}');
    expect(screen.getByRole('tab', { name: '采集历史', hidden: true }).closest('.wb-tab')).toHaveAttribute('data-pinned', 'true');
    expect(screen.queryByRole('button', { name: '关闭 采集历史', hidden: true })).not.toBeInTheDocument();

    const closeWorkflowBtn = within(popover).getByRole('button', { name: '从列表关闭 工作流设计器' });
    for (let step = 0; step < 15 && document.activeElement !== closeWorkflowBtn; step += 1) {
      await user.tab();
      expect(popover).toBeInTheDocument();
    }
    expect(closeWorkflowBtn).toHaveFocus();

    await user.keyboard('{Enter}');
    expect(screen.queryByRole('tab', { name: '工作流设计器', hidden: true })).not.toBeInTheDocument();

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: '所有已打开页签' })).not.toBeInTheDocument());

    fireEvent.contextMenu(screen.getByRole('tab', { name: '采集历史' }), { clientX: 50, clientY: 20 });
    const unpinMenuItem = await screen.findByRole('menuitem', { name: '取消固定页签' });
    unpinMenuItem.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: '关闭 采集历史' })).toBeInTheDocument();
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

    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    const popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(popover).getByRole('button', { name: '独立测量' }));

    expect(scrollIntoViewMock).toHaveBeenCalledWith({
      behavior: 'smooth',
      block: 'nearest',
      inline: 'nearest',
    });
  });

  it('continues closing subsequent clean tabs after confirming a dirty draft, aborts on cancel, and preserves pinned tabs in Workbench', async () => {
    const user = userEvent.setup();
    render(<Workbench simulationOnly />);

    const field = () => within(screen.getByRole('tabpanel')).getByRole('spinbutton', { name: '起始波长 (nm)' });
    await screen.findByRole('spinbutton', { name: '起始波长 (nm)' }, { timeout: 5_000 });
    fireEvent.change(field(), { target: { value: '700' } });

    const navigation = within(screen.getByRole('navigation', { name: '测量演示' }));
    await user.click(navigation.getByRole('button', { name: 'TASK-002' }));
    await user.click(within(screen.getByRole('navigation', { name: '工作台活动栏' })).getByRole('button', { name: '打开工作流设计器' }));
    await screen.findByRole('toolbar', { name: '工作流命令' }, { timeout: 5_000 });

    // Trigger batch close with dirty TASK-001 followed by clean TASK-002, then cancel: both remain open.
    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    let popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(popover).getByRole('button', { name: '关闭其他未固定页签' }));

    let dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('保存 TASK-001 的草稿？')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: '取消关闭' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(screen.getByRole('tablist', { name: '工作台文档' })).getAllByRole('tab')).toHaveLength(3);

    // Confirm discarding dirty TASK-001: batch close must continue and also close clean TASK-002.
    await user.click(screen.getByRole('tab', { name: '工作流设计器' }));
    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(popover).getByRole('button', { name: '关闭其他未固定页签' }));

    dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('保存 TASK-001 的草稿？')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: '放弃更改' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await waitFor(() => {
      const remaining = within(screen.getByRole('tablist', { name: '工作台文档' })).getAllByRole('tab');
      expect(remaining.map((tab) => tab.textContent)).toEqual(['工作流设计器']);
    });

    // Re-open TASK-002 (pinned) and dirty TASK-001, verify pinned TASK-002 survives batch close.
    await user.click(within(screen.getByRole('navigation', { name: '工作台活动栏' })).getByRole('button', { name: '打开测量演示' }));
    const demoNav = () => within(screen.getByRole('navigation', { name: '测量演示' }));
    await user.click(demoNav().getByRole('button', { name: 'TASK-001' }));
    fireEvent.change(field(), { target: { value: '705' } });
    await user.click(demoNav().getByRole('button', { name: 'TASK-002' }));

    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(popover).getByRole('button', { name: '固定 TASK-002' }));
    await user.keyboard('{Escape}');

    await user.click(screen.getByRole('tab', { name: '工作流设计器' }));
    await user.click(screen.getByRole('button', { name: '所有已打开页签' }));
    popover = screen.getByRole('dialog', { name: '所有已打开页签' });
    await user.click(within(popover).getByRole('button', { name: '关闭其他未固定页签' }));

    dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('保存 TASK-001 的草稿？')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: '放弃更改' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await waitFor(() => {
      const remaining = within(screen.getByRole('tablist', { name: '工作台文档' })).getAllByRole('tab');
      expect(remaining.map((tab) => tab.textContent)).toEqual(['TASK-002', '工作流设计器']);
      expect(screen.getByRole('tab', { name: '工作流设计器' })).toHaveAttribute('aria-selected', 'true');
      expect(screen.getByRole('tab', { name: 'TASK-002' })).toHaveAttribute('aria-selected', 'false');
    });
  }, 15_000);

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
    expect(result.current.batchNotice).toBe('已跳过正在处理中的文档：正在保存的工作流');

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
    expect(result.current.batchNotice).toBe('无法关闭正在处理中的文档：正在保存的工作流');

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });
    expect(result.current.closeTarget?.key).toBe('dirty');

    act(() => {
      result.current.cancelClose();
    });
    expect(result.current.batchNotice).toBe('已跳过正在处理中的文档：正在保存的工作流');

    await act(async () => {
      await result.current.requestCloseOthers('keep');
    });
    allowSave = false;
    await act(async () => {
      await result.current.finishClose(true);
    });
    expect(store.getState().documents.map((doc) => doc.key)).toEqual(['keep', 'busy', 'dirty']);
    expect(result.current.batchNotice).toBe('已跳过正在处理中的文档：正在保存的工作流');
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
