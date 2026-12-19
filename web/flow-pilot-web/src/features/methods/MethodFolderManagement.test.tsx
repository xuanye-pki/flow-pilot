import { focusManager, onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../infrastructure/http/apiError';
import { MethodLibraryWorkspace } from './MethodLibraryWorkspace';
import type { MethodApiClient, MethodFolder, MethodFolderDeleteImpact } from './methodApi';

const initial = [
  { folderId: 'source', parentFolderId: null, name: 'Source', libraryVersion: 1 },
  { folderId: 'nested', parentFolderId: 'source', name: 'Nested', libraryVersion: 1 },
  { folderId: 'target', parentFolderId: null, name: 'Destination', libraryVersion: 1 },
];
const initialImpact = { folderIds: ['source', 'nested'], methodIds: ['published-method'] };

function setup(canDelete = true) {
  let folders: MethodFolder[] = initial;
  const api = {
    getCapabilities: vi.fn(), list: vi.fn(async () => []), getMethod: vi.fn(),
    create: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    listFolders: vi.fn(async () => folders),
    moveFolder: vi.fn(async (id: string, parentFolderId: string | null, expectedVersion: number) => {
      folders = folders.map((folder) => folder.folderId === id ? { ...folder, parentFolderId, libraryVersion: expectedVersion + 1 } : folder);
      return folders.find((item) => item.folderId === id)!;
    }),
    getFolderPermissions: vi.fn(async () => ({ canDelete })),
    getFolderDeleteImpact: vi.fn(async () => initialImpact),
    deleteFolder: vi.fn(async (_id: string, _destination: string | null, impact: MethodFolderDeleteImpact) => {
      folders = folders.filter((item) => !impact.folderIds.includes(item.folderId));
      return impact;
    }),
  } satisfies MethodApiClient;
  const query = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(<QueryClientProvider client={query}><MethodLibraryWorkspace api={api} onOpenMethod={vi.fn()} onNewMethod={vi.fn()} /></QueryClientProvider>);
  return api;
}

const tree = () => within(screen.getByRole('tree', { name: '方法库目录树' }));
async function treeLabel(name: string) {
  return (await tree().findByText(name, { exact: true })).closest<HTMLElement>('.MuiTreeItem-content')!;
}

describe('method folder management', () => {
  it('only moves to real nodes and root, never to own descendants or virtual views', async () => {
    const api = setup();
    const source = await treeLabel('Source');
    const nested = await treeLabel('Nested');
    const all = await treeLabel('全部方法');
    const dest = await treeLabel('Destination');
    const transfer = { effectAllowed: 'none', dropEffect: 'none', setData: vi.fn() };
    fireEvent.dragStart(source, { dataTransfer: transfer });
    fireEvent.dragOver(nested, { dataTransfer: transfer });
    expect(nested).not.toHaveClass('method-folder-drop-target');
    fireEvent.drop(nested, { dataTransfer: transfer });
    expect(api.moveFolder).not.toHaveBeenCalled();

    fireEvent.dragStart(source, { dataTransfer: transfer });
    fireEvent.dragOver(all, { dataTransfer: transfer });
    expect(all).not.toHaveClass('method-folder-drop-target');
    fireEvent.drop(all, { dataTransfer: transfer });
    expect(api.moveFolder).not.toHaveBeenCalled();
    fireEvent.dragEnd(source, { dataTransfer: transfer });

    fireEvent.dragStart(source, { dataTransfer: transfer });
    fireEvent.dragOver(dest, { dataTransfer: transfer });
    expect(dest).toHaveClass('method-folder-drop-target');
    fireEvent.drop(dest, { dataTransfer: transfer });
    await waitFor(() => expect(api.moveFolder).toHaveBeenCalledExactlyOnceWith('source', 'target', 1));
    expect(within(dest.closest('[role="treeitem"]')!).getByRole('treeitem', { name: 'Source' })).toBeInTheDocument();

    const movedSource = await treeLabel('Source');
    const root = await treeLabel('方法文件夹');
    fireEvent.dragStart(movedSource, { dataTransfer: transfer });
    fireEvent.dragOver(root, { dataTransfer: transfer });
    fireEvent.drop(root, { dataTransfer: transfer });
    await waitFor(() => expect(api.moveFolder).toHaveBeenLastCalledWith('source', null, 2));
  });

  it('uses the current library version only after a second explicit confirmation', async () => {
    const api = setup();
    api.moveFolder.mockRejectedValueOnce(new ApiError(409, 'MethodLibraryVersionConflict', '库属性已更新。', {
      extensions: { currentLibraryVersion: 2, currentFolder: { ...initial[0], name: 'Remote name', libraryVersion: 2 } },
    }));
    const source = await treeLabel('Source');
    const dest = await treeLabel('Destination');
    const transfer = { effectAllowed: 'none', dropEffect: 'none', setData: vi.fn() };
    fireEvent.dragStart(source, { dataTransfer: transfer });
    fireEvent.dragOver(dest, { dataTransfer: transfer });
    fireEvent.drop(dest, { dataTransfer: transfer });
    const dialog = within(await screen.findByRole('dialog', { name: '移动文件夹' }));
    expect(await dialog.findByText(/v2 · Remote name/)).toBeInTheDocument();
    expect(dialog.getByText('Destination', { selector: 'strong' })).toBeVisible();
    expect(api.moveFolder).toHaveBeenCalledExactlyOnceWith('source', 'target', 1);
    await userEvent.click(dialog.getByRole('button', { name: '移动' }));
    await waitFor(() => expect(api.moveFolder).toHaveBeenLastCalledWith('source', 'target', 2));
    expect(api.moveFolder).toHaveBeenCalledTimes(2);
  });

  it('does not offer deletion if the Server denies permission', async () => {
    const api = setup(false);
    fireEvent.contextMenu(await treeLabel('Source'), { clientX: 10, clientY: 10 });
    await screen.findByRole('menuitem', { name: '移动' });
    expect(screen.queryByRole('menuitem', { name: '删除文件夹' })).not.toBeInTheDocument();
    expect(api.getFolderDeleteImpact).not.toHaveBeenCalled();
  });

  it('shows destructive impact and the persisted destination; requires a fresh confirmation after a conflict', async () => {
    const user = userEvent.setup();
    const api = setup();
    const nextImpact = { folderIds: ['source', 'nested'], methodIds: ['another-method'] };
    api.getFolderDeleteImpact.mockResolvedValueOnce(initialImpact).mockResolvedValue(nextImpact);
    api.deleteFolder.mockRejectedValueOnce(new ApiError(409, 'FolderDeleteImpactChanged', '文件夹内容已变更，请重新核对删除预览。'));

    fireEvent.contextMenu(await treeLabel('Source'), { clientX: 10, clientY: 10 });
    await user.click(await screen.findByRole('menuitem', { name: '删除文件夹' }));
    const dialog = within(screen.getByRole('dialog', { name: '删除文件夹' }));
    expect(await dialog.findByText(/其中 1 个方法/)).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: /方法库 \/ Source \/ Nested/ })).toHaveAttribute('aria-disabled', 'true');
    expect(dialog.getByText('未分配（方法库根目录）', { selector: 'strong' })).toBeVisible();
    await user.click(dialog.getByRole('button', { name: /方法库 \/ Destination/ }));
    await user.type(dialog.getByRole('textbox', { name: '筛选文件夹路径' }), 'not visible');
    expect(dialog.getByText('所选目录不在筛选结果中，选择仍然有效。')).toBeVisible();
    expect(dialog.getByText('Destination', { selector: 'strong' })).toBeVisible();

    await act(async () => {
      focusManager.setFocused(false);
      onlineManager.setOnline(false);
      focusManager.setFocused(true);
      onlineManager.setOnline(true);
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(api.getFolderDeleteImpact).toHaveBeenCalledTimes(1);
    await user.click(dialog.getByRole('button', { name: '删除文件夹' }));
    expect(api.deleteFolder).toHaveBeenCalledExactlyOnceWith('source', 'target', initialImpact);
    await waitFor(() => expect(api.getFolderDeleteImpact).toHaveBeenCalledTimes(2));
    expect(dialog.getByText(/其中 1 个方法/)).toBeInTheDocument();
    expect(dialog.getByText('文件夹内容已变更，请重新核对删除预览。')).toBeVisible();
    await user.click(dialog.getByRole('button', { name: '删除文件夹' }));
    expect(api.deleteFolder).toHaveBeenLastCalledWith('source', 'target', nextImpact);
    await waitFor(() => expect(tree().queryByText('Source')).not.toBeInTheDocument());
  });
});
