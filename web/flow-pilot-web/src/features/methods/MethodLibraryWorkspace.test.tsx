import { mockPagedMethodLibrary } from './methodLibraryTestFixture';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodLibraryWorkspace } from './MethodLibraryWorkspace';
import { methodFoldersKey } from './methodFolderUi';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodDetail, WavelengthScanMethodSummary } from './methodApi';

const version = {
  draftVersion: 1,
  latestPublishedRevisionNumber: null,
  latestPublishedRevisionId: null,
  latestPublishedAtUtc: null,
  hasUnpublishedChanges: true,
  updatedAtUtc: '2026-12-19T00:00:00Z',
} as const;
const dna: WavelengthScanMethodSummary = {
  ...version, methodId: 'dna', methodCode: 'M-001', name: 'DNA Purity',
  description: 'DNA scan quantitation', acquisitionType: null, methodType: 'ScanningQuant', folderId: 'nested',
};
const scan: WavelengthScanMethodSummary = {
  ...version, methodId: 'scan', methodCode: 'M-002', name: 'Visible scan',
  description: null, acquisitionType: 'MpWavelengthScan', methodType: 'Scan', folderId: null,
};

function details(row: WavelengthScanMethodSummary): WavelengthScanMethodDetail {
  return {
    ...row, createdAtUtc: row.updatedAtUtc, effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
    configuration: row === dna
      ? { methodType: 'ScanningQuant', schemaVersion: 1, instrumentModel: 'Lambda 365+',
          acquisition: { startWavelengthNm: 400, endWavelengthNm: 200, intervalNm: 1, speedNmPerMin: 480 }, analyticalWavelengthNm: 260 }
      : { methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 35 Peak', acquisition: {
          startWavelengthNm: 700, endWavelengthNm: 400, intervalNm: 1, slitBandwidthNm: 1, scanSpeedCode: 7,
          measurementMode: 'Absorbance', lampSwitchWavelengthNm: 340, uvLampEnabled: true, visibleLampEnabled: true,
        } },
  };
}

const folders: MethodFolder[] = [
  { folderId: 'science', parentFolderId: null, name: 'Biochemistry', libraryVersion: 1 },
  { folderId: 'nested', parentFolderId: 'science', name: 'DNA / Purity', libraryVersion: 1 },
  { folderId: 'empty', parentFolderId: null, name: 'Empty folder', libraryVersion: 1 },
];

function setup(readDetails = details, canFavorite = true, methods = [dna, scan], availableFolders = folders,
  moveMethod?: MethodApiClient['moveMethod']) {
  const api: MethodApiClient = {
    getCapabilities: vi.fn(),
    list: vi.fn(async (query?: string) => methods.filter((item) => !query || (item.name + ' ' + item.methodCode).includes(query))),
    listFolders: vi.fn(async () => availableFolders),
    moveMethod,
    getMethod: vi.fn(async (id) => readDetails(methods.find(method => method.methodId === id)!)),
    create: vi.fn(),
    saveDraft: vi.fn(),
    validate: vi.fn(),
    publish: vi.fn(),
    listRevisions: vi.fn(),
    getRevision: vi.fn(),
  };
  const open = vi.fn();
  const newMethod = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  mockPagedMethodLibrary(api, row => readDetails(row).configuration.instrumentModel, canFavorite);
  render(<QueryClientProvider client={client}><MethodLibraryWorkspace api={api} onOpenMethod={open} onNewMethod={newMethod} /></QueryClientProvider>);
  return { api, client, open, newMethod };
}

const inspector = () => within(screen.getByLabelText('方法详情'));
const tree = () => within(screen.getByRole('tree', { name: '方法库目录树' }));
const path = () => within(screen.getByRole('navigation', { name: '当前目录路径' }));
const findRow = async (button: string) =>
  (await screen.findByRole('button', { name: button })).closest<HTMLElement>('[role="row"]')!;
const cell = (row: HTMLElement) => within(row).getByText(row.textContent?.includes('Visible scan') ? 'Scan' : 'Scanning quant').closest<HTMLElement>('[role="gridcell"]')!;


describe('C5 local Blank and Clone dialog defaults', () => {
  const deep: MethodFolder = { folderId: 'deep', parentFolderId: 'nested', name: 'Third level', libraryVersion: 1 };
  const savedDeepScan = { ...scan, methodId: 'deep-scan', methodCode: 'M-003', name: 'Deep Scan', folderId: deep.folderId };
  const begin = async () => {
    await screen.findByRole('button', { name: '打开 Visible scan' });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    return { user, dialog };
  };
  const destination = (dialog: ReturnType<typeof within>) => dialog.getByRole('status');
  const cloneSource = (dialog: ReturnType<typeof within>, name: RegExp) =>
    within(dialog.getByRole('list', { name: '克隆来源' })).findByRole('button', { name });
  const openClone = (dialog: ReturnType<typeof within>) => dialog.getByRole('button', { name: '克隆并打开编辑器' });

  it('opens an unsaved Blank without a preset and keeps a custom name separate from Clone', async () => {
    const { newMethod, api } = setup();
    const { user, dialog } = await begin();
    expect(dialog.getByRole('button', { name: 'Lambda 35 Peak' })).toHaveAttribute('aria-pressed', 'true');
    expect(dialog.getByRole('radio', { name: 'Scan' })).toBeChecked();
    expect(dialog.getByRole('radio', { name: 'Thermal denaturation' })).toBeDisabled();
    const getName = () => dialog.getByRole('textbox', { name: '方法名称' });
    expect(getName()).toHaveValue('New_Scan');
    await user.click(dialog.getByRole('radio', { name: 'Wavelength program' }));
    expect(getName()).toHaveValue('New_WavelengthProgram');
    await user.clear(getName());
    await user.type(getName(), 'My working name');
    await user.click(dialog.getByRole('radio', { name: 'Time Drive' }));
    expect(getName()).toHaveValue('My working name');
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(await cloneSource(dialog, /Visible scan/u));
    expect(getName()).toHaveValue('Visible scan_Copy');
    await user.click(dialog.getByRole('button', { name: '空白方法' }));
    expect(getName()).toHaveValue('My working name');
    await user.clear(getName());
    await user.keyboard('{Enter}');
    expect(newMethod).toHaveBeenCalledExactlyOnceWith({ name: 'New_TimeDrive', methodType: 'TimeDrive', folderId: null });
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('does not silently retarget an open Blank when its original folder disappears', async () => {
    const { newMethod, api, client } = setup();
    const user = userEvent.setup();
    await screen.findByRole('button', { name: '打开 Visible scan' });
    await user.click(tree().getByText('DNA / Purity', { exact: true }));
    await screen.findByRole('button', { name: '打开 DNA Purity' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    const openBlank = dialog.getByRole('button', { name: '创建并打开编辑器' });
    expect(destination(dialog)).toHaveTextContent('DNA / Purity');
    await act(() => { client.setQueryData(methodFoldersKey, folders.filter((folder) => folder.folderId !== 'nested')); });
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('未选择文件夹'));
    expect(openBlank).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: '目标文件夹' })).getByRole('button', { name: /^方法库(?: 当前| 最近)?$/u }));
    await user.click(openBlank);
    expect(newMethod).toHaveBeenCalledExactlyOnceWith({ name: 'New_Scan', methodType: 'Scan', folderId: null });
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('suggests the explicit current Clone source folder even when filters hide the source and path', async () => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], [...folders, deep]);
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    const deepRow = await cloneSource(dialog, /Deep Scan/u);
    expect(deepRow).toHaveAttribute('aria-pressed', 'false');
    expect(openClone(dialog)).toBeDisabled();
    await user.click(deepRow);
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('Third level'));
    await user.type(dialog.getByRole('textbox', { name: '搜索来源方法' }), 'Visible scan');
    await user.type(dialog.getByRole('textbox', { name: '筛选文件夹路径' }), 'Empty');
    expect(await cloneSource(dialog, /Visible scan/u)).toHaveAttribute('aria-pressed', 'false');
    expect(destination(dialog)).toHaveTextContent('Third level');
    await user.click(openClone(dialog));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      folderId: 'deep', origin: { operation: 'Clone', sourceMethodId: 'deep-scan', sourceDraftVersion: 1 },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it.each([false, true])('keeps explicit root or staged root fixed through a late eligible Clone read (staged: %s)', async (stageFolder) => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], [...folders, deep]);
    let finish!: (detail: WavelengthScanMethodDetail) => void;
    vi.mocked(api.getMethod).mockImplementation((id) => id === savedDeepScan.methodId
      ? new Promise(resolve => { finish = resolve; }) : Promise.resolve(details(scan)));
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: '目标文件夹' })).getByRole('button', { name: /^方法库 当前$/u }));
    if (stageFolder) {
      await user.click(dialog.getByRole('checkbox', { name: '在所选目录下新建文件夹' }));
      await user.type(dialog.getByRole('textbox', { name: '新文件夹名称' }), 'Nested QA');
    }
    finish(details(savedDeepScan));
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    expect(destination(dialog)).not.toHaveTextContent('Third level');
    await user.click(openClone(dialog));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      ...(stageFolder ? { newFolder: { name: 'Nested QA', parentFolderId: null } } : { folderId: null }),
      origin: { operation: 'Clone', sourceMethodId: 'deep-scan', sourceDraftVersion: 1 },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it.each([false, true])('waits for a fresh same-version moved source before suggesting its folder (explicit root: %s)', async (chooseRoot) => {
    const { newMethod, api, client } = setup(details, true, [savedDeepScan, scan], [...folders, deep]);
    client.setDefaultOptions({ queries: { retry: false, staleTime: 15_000 } });
    const sourceKey = ['methods', 'clone-source', savedDeepScan.methodId, savedDeepScan.draftVersion];
    client.setQueryData(sourceKey, details(savedDeepScan));
    let finish!: (detail: WavelengthScanMethodDetail) => void;
    vi.mocked(api.getMethod).mockImplementation((id) => id === savedDeepScan.methodId
      ? new Promise(resolve => { finish = resolve; }) : Promise.resolve(details(scan)));
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(client.getQueryState(sourceKey)?.fetchStatus).toBe('fetching'));
    expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId);
    expect(destination(dialog)).toHaveTextContent('未选择文件夹');
    const stage = dialog.getByRole('checkbox', { name: '在所选目录下新建文件夹' });
    expect(stage).toBeDisabled();
    expect(openClone(dialog)).toBeDisabled();
    if (chooseRoot) {
      await user.click(within(dialog.getByRole('list', { name: '目标文件夹' })).getByRole('button', { name: /^方法库 当前$/u }));
      expect(stage).toBeEnabled();
    }
    finish({ ...details(savedDeepScan), folderId: 'empty' });
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    expect(destination(dialog)).toHaveTextContent(chooseRoot ? '方法库' : 'Empty folder');
    if (chooseRoot) expect(destination(dialog)).not.toHaveTextContent('Empty folder');
    await user.click(openClone(dialog));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      folderId: chooseRoot ? null : 'empty',
      origin: { operation: 'Clone', sourceMethodId: 'deep-scan', sourceDraftVersion: 1 },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('does not let a late previous source selection re-route a completed different selection', async () => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], [...folders, deep]);
    let finish!: (detail: WavelengthScanMethodDetail) => void;
    vi.mocked(api.getMethod).mockImplementation((id) => id === savedDeepScan.methodId
      ? new Promise(resolve => { finish = resolve; }) : Promise.resolve(details(scan)));
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId));
    await user.click(await cloneSource(dialog, /Visible scan/u));
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    finish(details(savedDeepScan));
    expect(destination(dialog)).not.toHaveTextContent('Third level');
    await user.click(dialog.getByRole('button', { name: '取消' }));
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('blocks an unavailable source path rather than silently opening a Clone at root', async () => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], folders);
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('未选择文件夹'));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: '目标文件夹' })).getByRole('button', { name: /^方法库 当前$/u }));
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    await user.click(openClone(dialog));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ folderId: null }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);
});

describe('C1 method-library navigation and inspection', () => {
  it('preselects a drop destination but does not move until confirmation, using the original library version', async () => {
    const user = userEvent.setup();
    const row = { ...scan, libraryVersion: 7 };
    const moveMethod = vi.fn(async () => ({ ...row, folderId: 'empty', libraryVersion: 8 }));
    const { open } = setup(details, true, [row], folders, moveMethod);
    const button = await screen.findByRole('button', { name: '打开 Visible scan' });
    const target = () => tree().getByText('Empty folder', { exact: true }).closest('.MuiTreeItem-content')!;
    const state = new Map<string, string>();
    const dataTransfer = {
      setData: (key: string, value: string) => state.set(key, value), getData: (key: string) => state.get(key) ?? '',
      get types() { return [...state.keys()]; }, effectAllowed: 'none', dropEffect: 'none',
    };
    state.set('application/x-flow-pilot-method', 'external-data');
    fireEvent.drop(target(), { dataTransfer });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(button).toHaveAttribute('draggable', 'true');
    fireEvent.dragStart(button, { dataTransfer });
    dataTransfer.setData('application/x-flow-pilot-method', 'tampered-marker');
    fireEvent.drop(target(), { dataTransfer });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(moveMethod).not.toHaveBeenCalled();
    const drag = () => {
      fireEvent.dragStart(button, { dataTransfer });
      fireEvent.dragOver(target(), { dataTransfer });
      fireEvent.drop(target(), { dataTransfer });
      return screen.findByRole('dialog', { name: '移动方法' });
    };
    let dialog = await drag();
    expect(within(dialog).getByText(/编辑器中的未保存修改会保留，不会自动保存/u)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: /方法库 \/ Empty folder/u })).toHaveAttribute('aria-pressed', 'true');
    expect(moveMethod).not.toHaveBeenCalled();
    await user.click(within(dialog).getByRole('button', { name: '取消' }));
    expect(moveMethod).not.toHaveBeenCalled();
    dialog = await drag();
    await user.click(within(dialog).getByRole('button', { name: '移动' }));
    expect(moveMethod).toHaveBeenCalledExactlyOnceWith(row.methodId, 'empty', 7);
    expect(open).not.toHaveBeenCalled();
  });

  it('toggles all known folder branches without changing the active filtered directory', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    const nested = () => tree().queryByRole('treeitem', { name: /DNA \/ Purity/u });
    await user.click(await tree().findByText('DNA / Purity', { exact: true }));
    await findRow('打开 DNA Purity');
    const search = screen.getByRole('textbox', { name: '搜索方法' });
    fireEvent.change(search, { target: { value: 'DNA' } });
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(
      expect.objectContaining({ Query: 'DNA', FolderOnly: true, FolderId: 'nested' }),
    ));
    await user.click(cell(await findRow('打开 DNA Purity')));
    expect(await inspector().findByRole('heading', { name: dna.name })).toBeInTheDocument();
    const reads = vi.mocked(api.browseLibrary!).mock.calls.length;
    const collapse = screen.getByRole('button', { name: '折叠全部文件夹' });
    collapse.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(nested()).not.toBeInTheDocument());
    expect(tree().getByText('Biochemistry', { exact: true })).toBeVisible();
    expect(path().getByRole('button', { name: /DNA \/ Purity/u })).toHaveAttribute('aria-current', 'location');
    expect(search).toHaveValue('DNA');
    expect(inspector().getByRole('heading', { name: dna.name })).toBeVisible();
    const expand = screen.getByRole('button', { name: '展开全部文件夹' });
    expect(expand).toHaveFocus();
    await user.keyboard(' ');
    await waitFor(() => expect(nested()).toHaveAttribute('aria-selected', 'true'));
    expect(api.browseLibrary).toHaveBeenCalledTimes(reads);
  });

  it('omits the grouped control when the ready folder tree contains only leaves', async () => {
    setup(details, true, [scan], folders.filter(folder => folder.parentFolderId === null));
    expect(await tree().findByText('Biochemistry', { exact: true })).toBeVisible();
    expect(screen.queryByRole('button', { name: /(?:展开|折叠)全部文件夹/u })).not.toBeInTheDocument();
  });

  it('keeps the actual sortable table headers with zero filtered rows and preserves folder context', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    const results = () => within(screen.getByRole('region', { name: '方法列表' }));
    await user.click(await tree().findByText('Biochemistry', { exact: true }));
    expect(await results().findByRole('button', { name: '打开文件夹 DNA / Purity' })).toBeInTheDocument();
    const search = screen.getByRole('textbox', { name: '搜索方法' });
    fireEvent.change(search, { target: { value: 'M-999' } });
    expect(await results().findByText('未找到匹配的方法。')).toHaveAttribute('role', 'status');
    expect(results().queryByRole('alert')).not.toBeInTheDocument();
    expect(inspector().getByText('未选择方法')).toBeInTheDocument();
    const filteredGrid = within(await results().findByRole('grid', { name: '方法库列表' }));
    const headers = filteredGrid.getAllByRole('columnheader');
    expect(headers.filter(header => header.hasAttribute('aria-sort'))).toHaveLength(1);
    expect(filteredGrid.getByRole('button', { name: '按名称排序' }).closest('[role="columnheader"]')).toHaveAttribute('aria-sort', 'ascending');
    expect(filteredGrid.queryAllByRole('gridcell')).toHaveLength(0);
    expect(results().queryByRole('button', { name: '打开文件夹 DNA / Purity' })).not.toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toBeInTheDocument();

    const modifiedHeader = filteredGrid.getByRole('button', { name: '按最后修改排序' }).closest<HTMLElement>('[role="columnheader"]')!;
    modifiedHeader.focus();
    expect(modifiedHeader).toHaveFocus();
    const sortQueries = vi.mocked(api.browseLibrary!).mock.calls.length;
    fireEvent.keyDown(modifiedHeader, { key: 'Enter', repeat: true });
    fireEvent.keyDown(modifiedHeader, { key: 'Enter', ctrlKey: true });
    expect(api.browseLibrary).toHaveBeenCalledTimes(sortQueries);
    await user.keyboard('{Enter}');
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      Query: 'M-999', FolderOnly: true, FolderId: 'science', Sort: 'modified', Descending: false, Page: 0,
    })));
    const sortedButton = await results().findByRole('button', { name: '按最后修改排序' });
    expect(sortedButton).toHaveAttribute('aria-pressed', 'true');
    expect(sortedButton.closest('[role="columnheader"]')).toHaveAttribute('aria-sort', 'ascending');
    expect(results().getByRole('button', { name: '按名称排序' }).closest('[role="columnheader"]')).not.toHaveAttribute('aria-sort');
    expect(await results().findByText('未找到匹配的方法。')).toBeInTheDocument();
    expect(results().queryByText('No Rows To Show')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '卡片' }));
    expect(results().getByText('未找到匹配的方法。')).toBeInTheDocument();
    expect(results().queryByRole('grid')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '表格' }));
    await user.click(results().getByRole('button', { name: '清除筛选' }));
    expect(search).toHaveValue('');
    expect(search).toHaveFocus();
    expect(await results().findByRole('button', { name: '打开文件夹 DNA / Purity' })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');

    await user.click(tree().getByText('Empty folder', { exact: true }));
    expect(await results().findByText('此文件夹暂无方法。')).toBeInTheDocument();
    expect(results().queryByRole('grid')).not.toBeInTheDocument();
    expect(results().queryByRole('button', { name: '清除筛选' })).not.toBeInTheDocument();
  }, 15_000);

  it('does not show a no-match action while a filtered request is pending or failed', async () => {
    const mock = setup().api.browseLibrary!;
    const browse = vi.mocked(mock).getMockImplementation()!;
    let rejectLookup!: (reason: Error) => void;
    const waiting = new Promise<never>((_, reject) => { rejectLookup = reject; });
    vi.mocked(mock).mockImplementation(query => query.Query === 'wait then fail' ? waiting : browse(query));
    const results = () => within(screen.getByRole('region', { name: '方法列表' }));
    expect(await results().findByRole('button', { name: '打开 DNA Purity' })).toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: '搜索方法' }), { target: { value: 'wait then fail' } });
    expect(await results().findByText('正在加载方法库…')).toBeInTheDocument();
    expect(results().queryByText('未找到匹配的方法。')).not.toBeInTheDocument();
    expect(results().queryByRole('button', { name: '清除筛选' })).not.toBeInTheDocument();
    rejectLookup(new Error('fixture lookup failed'));
    expect(await results().findByRole('alert')).toHaveTextContent('加载方法库失败');
    expect(results().queryByText('未找到匹配的方法。')).not.toBeInTheDocument();
  });

  it('opens a separate, non-submittable .wlmx mode and preserves the pending blank setup on return', async () => {
    const user = userEvent.setup();
    const { api, newMethod } = setup();
    await screen.findByRole('button', { name: '打开 Visible scan' });
    await user.click(tree().getByText('DNA / Purity', { exact: true }));
    await screen.findByRole('button', { name: '打开 DNA Purity' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const element = await screen.findByRole('dialog', { name: '新建方法' });
    const dialog = within(element);
    const blank = dialog.getByRole('button', { name: '空白方法' });
    const destination = () => dialog.getByText(/保存到：.*DNA \/ Purity \/ Staged QA/u);
    expect(blank).toHaveAttribute('aria-pressed', 'true');
    const blankName = dialog.getByRole('textbox', { name: '方法名称' });
    await user.clear(blankName);
    await user.type(blankName, 'Unsaved blank');
    await user.type(dialog.getByRole('textbox', { name: '方法说明（可选）' }), 'Keep this description');
    await user.click(dialog.getByRole('checkbox', { name: '在所选目录下新建文件夹' }));
    await user.type(dialog.getByRole('textbox', { name: '新文件夹名称' }), 'Staged QA');
    expect(destination()).toBeVisible();
    expect(dialog.getByRole('button', { name: '创建并打开编辑器' })).toBeEnabled();

    const reads = vi.mocked(api.getMethod).mock.calls.length;
    const lists = vi.mocked(api.browseLibrary!).mock.calls.length;
    const importMode = dialog.getByRole('button', { name: /^导入 \.wlmx$/u });
    importMode.focus();
    await user.keyboard('{Enter}');
    expect(importMode).toHaveFocus();
    expect(importMode).toHaveAttribute('aria-pressed', 'true');
    const panel = within(dialog.getByRole('region', { name: '导入方法文件' }));
    expect(panel.getByText('文件类型：.wlmx')).toBeVisible();
    expect(panel.getByText('暂不支持导入 .wlmx：文件格式和版本尚未完成验证。')).toBeVisible();
    const submit = dialog.getByRole('button', { name: /^导入方法$/u });
    expect(submit).toBeDisabled();
    expect(submit).toHaveAttribute('type', 'button');
    expect(submit).toHaveAccessibleDescription('暂不支持导入 .wlmx：文件格式和版本尚未完成验证。');
    expect(dialog.queryByRole('textbox')).not.toBeInTheDocument();
    expect(dialog.queryByText(/保存到：/u)).not.toBeInTheDocument();
    expect(element.querySelector('input[type="file"], [draggable="true"]')).toBeNull();
    expect(element.querySelector('button[type="submit"]')).toBeNull();
    fireEvent.submit(element);
    await user.keyboard('{Enter}');
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    expect(api.browseLibrary).toHaveBeenCalledTimes(lists);

    await user.click(blank);
    expect(dialog.getByRole('textbox', { name: '方法名称' })).toHaveValue('Unsaved blank');
    expect(dialog.getByRole('textbox', { name: '方法说明（可选）' })).toHaveValue('Keep this description');
    expect(dialog.getByRole('checkbox', { name: '在所选目录下新建文件夹' })).toBeChecked();
    expect(dialog.getByRole('textbox', { name: '新文件夹名称' })).toHaveValue('Staged QA');
    expect(destination()).toBeVisible();
    await user.click(importMode);
    await user.click(dialog.getByRole('button', { name: '取消' }));
    expect(screen.queryByRole('dialog', { name: '新建方法' })).not.toBeInTheDocument();
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('leaves the existing Clone draft source and metadata intact after visiting .wlmx', async () => {
    const user = userEvent.setup();
    const { api, newMethod } = setup();
    await screen.findByRole('button', { name: '打开 Visible scan' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const element = await screen.findByRole('dialog', { name: '新建方法' });
    const dialog = within(element);
    const cloneMode = dialog.getByRole('button', { name: '克隆现有方法' });
    const importMode = dialog.getByRole('button', { name: /^导入 \.wlmx$/u });
    await user.click(cloneMode);
    const sources = within(dialog.getByRole('list', { name: '克隆来源' }));
    await user.click(await sources.findByRole('button', { name: /Visible scan/u }));
    const name = dialog.getByRole('textbox', { name: '方法名称' });
    await user.clear(name);
    await user.type(name, 'Unchanged Clone');
    await user.type(dialog.getByRole('textbox', { name: '方法说明（可选）' }), 'Keep clone notes');
    await waitFor(() => expect(dialog.getByRole('button', { name: '克隆并打开编辑器' })).toBeEnabled());

    const reads = vi.mocked(api.getMethod).mock.calls.length;
    const lists = vi.mocked(api.browseLibrary!).mock.calls.length;
    await user.click(importMode);
    expect(dialog.queryByRole('list', { name: '克隆来源' })).not.toBeInTheDocument();
    expect(dialog.getByRole('button', { name: /^导入方法$/u })).toBeDisabled();
    fireEvent.submit(element);
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    expect(api.browseLibrary).toHaveBeenCalledTimes(lists);

    await user.click(cloneMode);
    expect(await within(dialog.getByRole('list', { name: '克隆来源' })).findByRole('button', { name: /Visible scan/u }))
      .toHaveAttribute('aria-pressed', 'true');
    expect(dialog.getByRole('textbox', { name: '方法名称' })).toHaveValue('Unchanged Clone');
    expect(dialog.getByRole('textbox', { name: '方法说明（可选）' })).toHaveValue('Keep clone notes');
    const clone = dialog.getByRole('button', { name: '克隆并打开编辑器' });
    await waitFor(() => expect(clone).toBeEnabled());
    await user.click(clone);
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'Unchanged Clone', description: 'Keep clone notes',
      origin: { operation: 'Clone', sourceMethodId: scan.methodId, sourceDraftVersion: scan.draftVersion },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('reaches the 26th clone source without search and holds its identity and staged destination across filtering', async () => {
    const user = userEvent.setup();
    const methods = Array.from({ length: 26 }, (_, i) => ({
      ...scan, name: `Clone source ${String(i + 1).padStart(2, '0')}`, methodId: `source-${i + 1}`, methodCode: `M-${i + 1}`,
    }));
    const { api, newMethod } = setup(details, true, methods);
    await screen.findByRole('button', { name: '打开 Clone source 01' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const d = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.click(d.getByRole('button', { name: '克隆现有方法' }));
    const list = within(d.getByRole('list', { name: '克隆来源' }));
    expect(await list.findByRole('button', { name: /Clone source 25/u })).toBeVisible();
    expect(list.queryByRole('button', { name: /Clone source 26/u })).not.toBeInTheDocument();
    const detailsRead = vi.mocked(api.getMethod).mock.calls.length;
    const next = d.getByRole('button', { name: '下一页克隆来源' });
    next.focus();
    await user.keyboard('{Enter}');
    const last = await list.findByRole('button', { name: /Clone source 26/u });
    expect(api.getMethod).toHaveBeenCalledTimes(detailsRead);
    await waitFor(() => expect(last).toHaveFocus());
    await user.keyboard('{Enter}');
    const name = d.getByRole('textbox', { name: '方法名称' });
    await user.clear(name);
    await user.type(name, 'New clone outside the filter');
    await user.click(d.getByRole('checkbox', { name: '在所选目录下新建文件夹' }));
    await user.type(d.getByRole('textbox', { name: '新文件夹名称' }), 'Staged clone folder');
    await user.type(d.getByRole('textbox', { name: '搜索来源方法' }), 'Clone source 01');
    expect(await list.findByRole('button', { name: /Clone source 01/u })).not.toHaveAttribute('aria-pressed', 'true');
    expect(d.getByText(/来源：Clone source 26/u)).toBeVisible();
    expect(name).toHaveValue('New clone outside the filter');
    expect(d.getByRole('textbox', { name: '新文件夹名称' })).toHaveValue('Staged clone folder');
    await user.click(d.getByRole('button', { name: '克隆并打开编辑器' }));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'New clone outside the filter',
      origin: { operation: 'Clone', sourceMethodId: 'source-26', sourceDraftVersion: 1 },
      newFolder: { name: 'Staged clone folder', parentFolderId: null },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('returns to the last available clone page after the result set shrinks', async () => {
    const user = userEvent.setup();
    const methods = Array.from({ length: 26 }, (_, i) => ({
      ...scan, name: `Clone source ${String(i + 1).padStart(2, '0')}`, methodId: `source-${i + 1}`, methodCode: `M-${i + 1}`,
    }));
    const { api, client } = setup(details, true, methods);
    await screen.findByRole('button', { name: '打开 Clone source 01' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const d = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.click(d.getByRole('button', { name: '克隆现有方法' }));
    const sources = within(d.getByRole('list', { name: '克隆来源' }));
    await sources.findByRole('button', { name: /Clone source 25/u });
    await user.click(d.getByRole('button', { name: '下一页克隆来源' }));
    expect(await sources.findByRole('button', { name: /Clone source 26/u })).toBeVisible();
    const lastRead = vi.mocked(api.getMethod).mock.calls.length;
    methods.pop();
    await act(async () => { await client.invalidateQueries({ queryKey: ['methods', 'list', 'clone-sources'] }); });
    expect(await sources.findByRole('button', { name: /Clone source 01/u })).toBeVisible();
    expect(sources.queryByRole('button', { name: /Clone source 26/u })).not.toBeInTheDocument();
    expect(vi.mocked(api.getMethod)).toHaveBeenCalledTimes(lastRead);
    expect(d.getByRole('button', { name: '克隆并打开编辑器' })).toBeDisabled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('moves focus within enabled clone sources without selecting or fetching until keyboard activation', async () => {
    const user = userEvent.setup();
    const first = { ...scan, methodId: 'first', name: 'A Scan', methodCode: 'M-010' };
    const unavailable = { ...scan, methodId: 'unavailable', name: 'B Future', methodCode: 'M-011', methodType: 'Future' };
    const second = { ...scan, methodId: 'second', name: 'C Scan', methodCode: 'M-012', description: 'Second source' };
    const last = { ...scan, methodId: 'last', name: 'D Scan', methodCode: 'M-013' };
    const { api, newMethod } = setup(details, true, [first, unavailable, second, last]);
    await screen.findByRole('button', { name: '打开 A Scan' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    const sources = within(dialog.getByRole('list', { name: '克隆来源' }));
    const a = await sources.findByRole('button', { name: /A Scan/u });
    const b = sources.getByRole('button', { name: /B Future/u });
    const c = sources.getByRole('button', { name: /C Scan/u });
    const d = sources.getByRole('button', { name: /D Scan/u });
    expect(b).toHaveAttribute('aria-disabled', 'true');
    const search = dialog.getByRole('textbox', { name: '搜索来源方法' });
    const name = dialog.getByRole('textbox', { name: '方法名称' });
    const description = dialog.getByRole('textbox', { name: '方法说明（可选）' });
    const open = dialog.getByRole('button', { name: '克隆并打开编辑器' });

    await user.click(search);
    await user.keyboard('{ArrowDown}{Home}{End}{Enter}');
    expect(search).toHaveFocus();
    await user.tab();
    expect(a).toHaveFocus();
    const reads = vi.mocked(api.getMethod).mock.calls.length;
    const lists = vi.mocked(api.browseLibrary!).mock.calls.length;

    await user.keyboard('{ArrowUp}');
    expect(a).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(c).toHaveFocus();
    await user.keyboard('{End}{ArrowDown}');
    expect(d).toHaveFocus();
    await user.keyboard('{Home}');
    expect(a).toHaveFocus();
    expect(open).toBeDisabled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    expect(api.browseLibrary).toHaveBeenCalledTimes(lists);

    await user.keyboard(' ');
    await waitFor(() => expect(open).toBeEnabled());
    expect(api.getMethod).toHaveBeenLastCalledWith(first.methodId);
    await user.clear(name);
    await user.type(name, 'Manual clone title');
    await user.type(description, 'Manual notes');
    a.focus();
    await user.keyboard('{End}{ArrowUp}');
    expect(c).toHaveFocus();
    expect(c).toHaveAttribute('aria-pressed', 'false');
    expect(a).toHaveAttribute('aria-pressed', 'true');
    expect(name).toHaveValue('Manual clone title');
    expect(description).toHaveValue('Manual notes');
    expect(api.getMethod).toHaveBeenCalledTimes(reads + 1);

    await user.keyboard('{Enter}');
    await waitFor(() => expect(open).toBeEnabled());
    expect(api.getMethod).toHaveBeenLastCalledWith(second.methodId);
    expect(c).toHaveAttribute('aria-pressed', 'true');
    expect(name).toHaveValue('C Scan_Copy');
    expect(description).toHaveValue('Second source');
    expect(newMethod).not.toHaveBeenCalled();
    await user.click(open);
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'C Scan_Copy', description: 'Second source',
      origin: { operation: 'Clone', sourceMethodId: second.methodId, sourceDraftVersion: 1 },
    }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('keeps search focus and selection when filtering clone sources to one match or none', async () => {
    const user = userEvent.setup();
    const second = { ...scan, methodId: 'second', name: 'Another scan', methodCode: 'M-003' };
    const { api, newMethod } = setup(details, true, [scan, second]);
    await screen.findByRole('button', { name: '打开 Visible scan' });
    await user.click(screen.getByRole('button', { name: '新建方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    await user.click(dialog.getByRole('button', { name: '克隆现有方法' }));
    const sources = within(dialog.getByRole('list', { name: '克隆来源' }));
    await user.click(await sources.findByRole('button', { name: /Visible scan/u }));
    const open = dialog.getByRole('button', { name: '克隆并打开编辑器' });
    await waitFor(() => expect(open).toBeEnabled());
    const reads = vi.mocked(api.getMethod).mock.calls.length;

    const search = dialog.getByRole('textbox', { name: '搜索来源方法' });
    await user.type(search, 'Another');
    await waitFor(() => expect(sources.getAllByRole('button')).toHaveLength(1));
    expect(search).toHaveFocus();
    await user.tab();
    const remaining = sources.getByRole('button', { name: /Another scan/u });
    expect(remaining).toHaveFocus();
    await user.keyboard('{Home}{ArrowDown}{ArrowUp}{End}');
    expect(remaining).toHaveFocus();
    expect(remaining).toHaveAttribute('aria-pressed', 'false');

    await user.clear(search);
    await user.type(search, 'No match');
    expect(await sources.findByText('没有匹配的方法。')).toBeInTheDocument();
    await user.keyboard('{Home}{ArrowDown}{End}{Enter}');
    expect(search).toHaveFocus();
    expect(dialog.getByRole('textbox', { name: '方法名称' })).toHaveValue('Visible scan_Copy');
    expect(open).toBeEnabled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    await user.click(dialog.getByRole('button', { name: '取消' }));
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('clones the selected saved Scanning Quant draft and exact decimals locally, not its published revision', async () => {
    const user = userEvent.setup();
    const exact = { startWavelengthNm: '400.00000000000000000000000001', endWavelengthNm: '200',
      intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260' };
    const publishedDna = { ...dna, latestPublishedRevisionNumber: 2, latestPublishedRevisionId: 'published-dna' };
    const { api, newMethod } = setup(row => row.methodId === dna.methodId
      ? { ...details(dna), scanningQuantDecimalText: exact } : details(row), true, [publishedDna, scan]);
    await user.click(await tree().findByRole('treeitem', { name: /全部方法/ }));
    const menu = async () => {
      await user.click(await screen.findByRole('button', { name: 'DNA Purity的更多操作' }));
      await user.click(screen.getByRole('menuitem', { name: '克隆为新方法' }));
      return within(await screen.findByRole('dialog', { name: '新建方法' }));
    };
    let dialog = await menu();
    await user.click(dialog.getByRole('button', { name: '取消' }));
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();

    dialog = await menu();
    expect(await dialog.findByText(/M-001 · r1 · Scanning quant · Lambda 365\+/)).toBeInTheDocument();
    const accept = dialog.getByRole('button', { name: '克隆并打开编辑器' });
    await waitFor(() => expect(accept).toBeEnabled());
    await user.click(accept);
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'DNA Purity_Copy', methodType: 'ScanningQuant', folderId: 'nested', scanningQuantDecimalText: exact,
      configuration: expect.objectContaining({ methodType: 'ScanningQuant', instrumentModel: 'Lambda 365+' }),
      origin: { operation: 'Clone', sourceMethodId: 'dna', sourceDraftVersion: 1 },
    }));
    expect(api.getRevision).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it.each([
    ['missing exact projection', details(dna), /完整精度信息/],
    ['stale draft version', { ...details(dna), draftVersion: 2 }, /来源草稿已变化或不可用/],
    ['unprojected accessory decimals', { ...details(dna), scanningQuantDecimalText: {
      startWavelengthNm: '400', endWavelengthNm: '200', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260',
    }, configuration: { ...details(dna).configuration, accessories: { sipper: { enabled: true, pumpSpeedRpm: 25 } } } },
    /尚未开放克隆或无法确认精度的附件数值/],
  ])('does not open a Scanning Quant clone when %s', async (_, detail, warning) => {
    const user = userEvent.setup();
    const { newMethod } = setup(row => row === dna ? detail : details(row));
    await user.click(await tree().findByRole('treeitem', { name: /全部方法/ }));
    await user.click(await screen.findByRole('button', { name: 'DNA Purity的更多操作' }));
    await user.click(screen.getByRole('menuitem', { name: '克隆为新方法' }));
    const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
    expect(await dialog.findByText(warning)).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: '克隆并打开编辑器' })).toBeDisabled();
    expect(newMethod).not.toHaveBeenCalled();
  }, 15_000);

  it.each(['complete', 'sparse', 'old server', 'wrong stage', 'dormant accessory'] as const)(
    'opens only a precise, safe Thermal draft locally (%s)', async (variant) => {
      const user = userEvent.setup();
      const thermal: WavelengthScanMethodSummary = {
        ...dna, methodId: 'thermal', name: 'Thermal reference', methodType: 'ThermalDenaturation',
      };
      const id = crypto.randomUUID();
      const sparse = variant === 'sparse';
      const otherFields = sparse ? {} : { startTemperatureC: 25, intervalTemperatureC: 1,
        toleranceTemperatureC: 0.2, waitSeconds: 1e-28, cycles: 1 };
      const projection = variant === 'old server' ? undefined : {
        wavelengthNm: '260.125000000000000000000001', ramp: [{
          id: variant === 'wrong stage' ? crypto.randomUUID() : id, targetTemperatureC: '95', rampRateCPerMin: '2.375',
          holdSeconds: '30.6250000000000000000000001',
          ...(sparse ? {} : { startTemperatureC: '25', intervalTemperatureC: '1',
            toleranceTemperatureC: '0.2', waitSeconds: '0.0000000000000000000000000001' }),
        }],
      };
      const detail: WavelengthScanMethodDetail = {
        ...details(dna), ...thermal, thermalDecimalText: projection,
        configuration: { methodType: 'ThermalDenaturation', schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengthNm: 260.125,
          ramp: [{ id, targetTemperatureC: 95, rampRateCPerMin: 2.375, holdSeconds: 30.625, ...otherFields }],
          ...(variant === 'dormant accessory' ? { accessories: { sipper: { enabled: false, pumpSpeedRpm: 25 } } } : {}),
        },
      };
      const { api, newMethod } = setup(row => row === thermal ? detail : details(row), true, [thermal, scan]);
      await user.click(await tree().findByRole('treeitem', { name: /全部方法/ }));
      await user.click(await screen.findByRole('button', { name: 'Thermal reference的更多操作' }));
      await user.click(screen.getByRole('menuitem', { name: '克隆为新方法' }));
      const dialog = within(await screen.findByRole('dialog', { name: '新建方法' }));
      const open = dialog.getByRole('button', { name: '克隆并打开编辑器' });
      if (variant === 'complete' || sparse) {
        if (sparse) expect(await dialog.findByText(/补齐空白项后再保存/)).toBeInTheDocument();
        await waitFor(() => expect(open).toBeEnabled());
        await user.click(open);
        expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
          thermalDecimalText: projection, configuration: detail.configuration,
          origin: { operation: 'Clone', sourceMethodId: 'thermal', sourceDraftVersion: 1 },
        }));
      } else {
        const reason = variant === 'dormant accessory' ? /尚未开放克隆或无法确认精度的附件数值/ : /完整精度信息/;
        expect(await dialog.findByText(reason)).toBeInTheDocument();
        expect(open).toBeDisabled();
        expect(newMethod).not.toHaveBeenCalled();
      }
      expect(api.create).not.toHaveBeenCalled();
      expect(api.getRevision).not.toHaveBeenCalled();
    }, 15_000);

  it('shows the actual offline Scan profile and energy mode without a native acquisition', async () => {
    setup((row): WavelengthScanMethodDetail => row === dna ? details(row) : {
      ...details(row),
      acquisitionType: null,
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 45',
        referenceAcquisition: {
          startWavelengthNm: 210.25, endWavelengthNm: 600, intervalNm: 0.5, speedNmPerMin: 120,
          slitBandwidthNm: 2, measurementMode: 'E1', lampSwitchWavelengthNm: null,
          uvLampEnabled: true, visibleLampEnabled: false,
        },
      },
    });
    await userEvent.click(cell(await findRow('打开 Visible scan')));
    expect(await inspector().findByText('Lambda 45')).toBeInTheDocument();
    expect(inspector().getByText('210.25–600 nm')).toBeInTheDocument();
    expect(inspector().getByText('E1')).toBeInTheDocument();
  });
  it('synchronizes quick views, true library totals, folder scope, breadcrumb, and empty views', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    expect(await tree().findByRole('treeitem', { name: /全部方法/ })).toHaveAttribute('aria-selected', 'true');
    expect(await inspector().findByText('Lambda 365+')).toBeInTheDocument();
    expect(inspector().getByText('260 nm')).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /Biochemistry/ })).toHaveAttribute('aria-description', '1 个方法');
    expect(path().getByText('/ 全部方法')).toHaveAttribute('aria-current', 'location');

    await user.click(tree().getByText('收藏', { exact: true }));
    expect(await screen.findByText(/还没有收藏/)).toBeInTheDocument();
    expect(inspector().queryByText('260 nm')).not.toBeInTheDocument();
    await user.click(tree().getByText('全部方法', { exact: true }));
    await user.click(await screen.findByRole('button', { name: '收藏 DNA Purity' }));
    await screen.findByRole('button', { name: '取消收藏 DNA Purity' });
    await user.click(tree().getByText('收藏', { exact: true }));
    expect(tree().getByRole('treeitem', { name: /^收藏/ })).toHaveAttribute('aria-description', '1 个方法');
    await waitFor(async () => expect(await findRow('打开 DNA Purity')).toHaveAttribute('aria-selected', 'true'));
    expect(screen.queryByRole('button', { name: '打开 Visible scan' })).not.toBeInTheDocument();

    await user.click(tree().getByText('Biochemistry', { exact: true }));
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');
    const nestedRow = await findRow('打开文件夹 DNA / Purity');
    await user.dblClick(within(nestedRow).getByText('文件夹'));
    expect(await path().findByRole('button', { name: /DNA \/ Purity/ })).toHaveAttribute('aria-current', 'location');
    fireEvent.change(screen.getByRole('textbox', { name: '搜索方法' }), { target: { value: 'bad query' } });
    await waitFor(() => expect(api.list).toHaveBeenCalledWith('bad query'), { timeout: 4000 });
    expect(await screen.findByText('未找到匹配的方法。', {}, { timeout: 4000 })).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toHaveAttribute('aria-description', '1 个方法');
    expect(tree().getByRole('treeitem', { name: /全部方法/ })).toHaveTextContent('2');
    await user.click(within(screen.getByRole('region', { name: '方法列表' })).getByRole('button', { name: '清除筛选' }));
    await user.click(await screen.findByRole('button', { name: '仅显示收藏' }));
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      FolderOnly: true, FolderId: 'nested', FavoritesOnly: true, Page: 0,
    })));

    await user.click(tree().getByText('Empty folder', { exact: true }));
    await user.click(await screen.findByRole('button', { name: '仅显示收藏' }));
    expect(await screen.findByText('此文件夹暂无方法。')).toBeInTheDocument();
    expect(inspector().getByText('选择一个方法或文件夹查看详情。')).toBeInTheDocument();
  }, 15000);

  it('keeps combined folder filters scoped to methods in both views and restores the folder on reset', async () => {
    const user = userEvent.setup();
    const { api } = setup(details, true, [dna, { ...scan, folderId: 'science' }]);
    const results = () => within(screen.getByRole('region', { name: '方法列表' }));
    const childName = '打开文件夹 DNA / Purity';

    await user.click(await tree().findByText('Biochemistry', { exact: true }));
    const folderRow = await findRow(childName);
    await user.click(within(folderRow).getByText('文件夹'));
    expect(inspector().getByRole('heading', { name: 'DNA / Purity' })).toBeInTheDocument();
    await user.click(await results().findByRole('button', { name: '收藏 Visible scan' }));
    await results().findByRole('button', { name: '取消收藏 Visible scan' });
    await user.click(screen.getByRole('button', { name: '仅显示收藏' }));
    screen.getByRole('combobox', { name: '方法类型' }).focus();
    await user.keyboard('{Enter}');
    (await screen.findByRole('option', { name: 'Scan' })).focus();
    await user.keyboard('{Enter}');
    screen.getByRole('combobox', { name: '草稿状态' }).focus();
    await user.keyboard('{Enter}');
    (await screen.findByRole('option', { name: '未发布' })).focus();
    await user.keyboard('{Enter}');
    fireEvent.change(screen.getByRole('textbox', { name: '搜索方法' }), { target: { value: ' M-002 ' } });

    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      Query: 'M-002', FolderOnly: true, FolderId: 'science', MethodType: 'Scan',
      Status: 'draft', FavoritesOnly: true, Page: 0,
    })));
    expect(await results().findByRole('button', { name: '打开 Visible scan' })).toBeInTheDocument();
    expect(results().queryByRole('button', { name: childName })).not.toBeInTheDocument();
    expect(inspector().getByRole('heading', { name: 'Visible scan' })).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');

    await user.click(screen.getByRole('button', { name: '卡片' }));
    expect(results().getByRole('button', { name: '打开 Visible scan' })).toBeInTheDocument();
    expect(results().queryByRole('button', { name: childName })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: '搜索方法' }), { target: { value: 'M-999' } });
    expect(await results().findByText('未找到匹配的方法。')).toBeInTheDocument();
    expect(results().queryByRole('button', { name: childName })).not.toBeInTheDocument();
    expect(inspector().getByText('选择一个方法或文件夹查看详情。')).toBeInTheDocument();

    await user.click(results().getByRole('button', { name: '清除筛选' }));
    expect(await results().findByRole('button', { name: childName })).toBeInTheDocument();
    expect(results().getByRole('button', { name: '打开 Visible scan' })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');
    expect(screen.getByRole('textbox', { name: '搜索方法' })).toHaveValue('');
    expect(screen.getByRole('button', { name: '仅显示收藏' })).toHaveAttribute('aria-pressed', 'false');
  }, 15000);

  it('focuses and selects without opening, activates via Enter and double-click, and keeps the context menu in sync', async () => {
    const user = userEvent.setup();
    const { open } = setup();
    const visible = await findRow('打开 Visible scan');
    await user.click(cell(visible));
    await waitFor(() => expect(visible).toHaveAttribute('aria-selected', 'true'));
    expect(await inspector().findByText('Lambda 35 Peak')).toBeInTheDocument();

    cell(visible).focus();
    await user.keyboard(' ');
    expect(open).not.toHaveBeenCalled();

    await user.keyboard('{Enter}');
    expect(open).toHaveBeenCalledExactlyOnceWith({ methodId: scan.methodId, name: scan.name });
    const dnaRow = await findRow('打开 DNA Purity');
    fireEvent.contextMenu(cell(dnaRow), { clientX: 100, clientY: 120 });
    expect(await screen.findByRole('menuitem', { name: '打开方法' })).toBeInTheDocument();
    await waitFor(() => expect(dnaRow).toHaveAttribute('aria-selected', 'true'));
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());

    await user.click(inspector().getByRole('button', { name: '关闭详情' }));
    expect(screen.queryByLabelText('方法详情')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '详情' }));
    expect(inspector().getByRole('heading', { name: dna.name })).toBeInTheDocument();

    await user.dblClick(cell(dnaRow));
    await waitFor(() => expect(open).toHaveBeenLastCalledWith({ methodId: dna.methodId, name: dna.name }));
    cell(dnaRow).focus();
    await user.keyboard('{Shift>}{F10}{/Shift}');
    expect(await screen.findByRole('menuitem', { name: '打开方法' })).toBeInTheDocument();
    await user.click(screen.getByRole('menuitem', { name: '打开方法' }));
    expect(open).toHaveBeenCalledTimes(3);
  }, 15000);
  it('does not promote anonymous local favorites or send a favorite write without a server owner', async () => {
    const user = userEvent.setup();
    localStorage.setItem('flow-pilot-method-favorites', JSON.stringify([dna.methodId]));
    try {
      const { api } = setup(details, false);
      const favorite = await screen.findAllByRole('button', { name: '登录后收藏' });
      expect(favorite.every(button => button.hasAttribute('disabled'))).toBe(true);
      await user.click(tree().getByText('收藏', { exact: true }));
      expect(await screen.findByText('登录后可以查看个人收藏。')).toBeInTheDocument();
      expect(api.setFavorite).not.toHaveBeenCalled();
      expect(localStorage.getItem('flow-pilot-method-favorites')).toBe(JSON.stringify([dna.methodId]));
    } finally {
      localStorage.removeItem('flow-pilot-method-favorites');
    }
  });

});
