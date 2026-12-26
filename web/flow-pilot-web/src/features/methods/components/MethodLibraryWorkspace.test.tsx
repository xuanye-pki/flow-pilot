import { mockPagedMethodLibrary } from '../api/methodLibraryTestFixture';
import { createFakeMethodApi } from '../api/methodApiTestHelper';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { MethodLibraryWorkspace } from './MethodLibraryWorkspace';
import { methodFoldersKey } from './methodFolderUi';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodDetail, WavelengthScanMethodSummary } from '../api/methodApi';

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
  const api = createFakeMethodApi({
    list: vi.fn(async (query?: string) => methods.filter((item) => !query || (item.name + ' ' + item.methodCode).includes(query))),
    listFolders: vi.fn(async () => availableFolders),
    ...(moveMethod ? { moveMethod } : {}),
    getMethod: vi.fn(async (id) => readDetails(methods.find(method => method.methodId === id)!)),
  });
  const open = vi.fn();
  const newMethod = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  mockPagedMethodLibrary(api, row => readDetails(row).configuration.instrumentModel, canFavorite);
  render(<QueryClientProvider client={client}><MethodLibraryWorkspace api={api} onOpenMethod={open} onNewMethod={newMethod} /></QueryClientProvider>);
  return { api, client, open, newMethod };
}

const inspector = () => within(screen.getByLabelText('Method details'));
const tree = () => within(screen.getByRole('tree', { name: 'Method library folder tree' }));
const path = () => within(screen.getByRole('navigation', { name: 'Current folder path' }));
const findRow = async (button: string) =>
  (await screen.findByRole('button', { name: button })).closest<HTMLElement>('[role="row"]')!;
const cell = (row: HTMLElement) => within(row).getByText(row.textContent?.includes('Visible scan') ? 'Scan' : 'Scanning Quant').closest<HTMLElement>('[role="gridcell"]')!;


describe('C5 local Blank and Clone dialog defaults', () => {
  const deep: MethodFolder = { folderId: 'deep', parentFolderId: 'nested', name: 'Third level', libraryVersion: 1 };
  const savedDeepScan = { ...scan, methodId: 'deep-scan', methodCode: 'M-003', name: 'Deep Scan', folderId: deep.folderId };
  const begin = async () => {
    await screen.findByRole('button', { name: 'Open Visible scan' });
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    return { user, dialog };
  };
  const destination = (dialog: ReturnType<typeof within>) => dialog.getByRole('status');
  const cloneSource = (dialog: ReturnType<typeof within>, name: RegExp) =>
    within(dialog.getByRole('list', { name: 'Clone sources' })).findByRole('button', { name });
  const openClone = (dialog: ReturnType<typeof within>) => dialog.getByRole('button', { name: 'Clone and open editor' });

  it('opens an unsaved Blank without a preset and keeps a custom name separate from Clone', async () => {
    const { newMethod, api } = setup();
    const { user, dialog } = await begin();
    expect(dialog.getByRole('button', { name: 'Lambda 35 Peak' })).toHaveAttribute('aria-pressed', 'true');
    expect(dialog.getAllByRole('button', { name: /^Lambda / }).map(button => button.textContent))
      .toEqual(['Lambda 35 Peak', 'Lambda 365+', 'Lambda 365']);
    expect(dialog.getByRole('radio', { name: 'Scan' })).toBeChecked();
    expect(dialog.getByRole('radio', { name: 'Thermal Denaturation' })).toBeDisabled();
    const getName = () => dialog.getByRole('textbox', { name: 'Method name' });
    expect(getName()).toHaveValue('New_Scan');
    await user.click(dialog.getByRole('radio', { name: 'Wavelength Program' }));
    expect(getName()).toHaveValue('New_WavelengthProgram');
    fireEvent.change(getName(), { target: { value: 'My working name' } });
    await user.click(dialog.getByRole('radio', { name: 'Time Drive' }));
    expect(getName()).toHaveValue('My working name');
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(await cloneSource(dialog, /Visible scan/u));
    expect(getName()).toHaveValue('Visible scan_Copy');
    await user.click(dialog.getByRole('button', { name: 'Blank method' }));
    expect(getName()).toHaveValue('My working name');
    await user.clear(getName());
    await user.keyboard('{Enter}');
    expect(newMethod).toHaveBeenCalledExactlyOnceWith({ name: 'New_TimeDrive', methodType: 'TimeDrive', folderId: null });
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('does not silently retarget an open Blank when its original folder disappears', async () => {
    const { newMethod, api, client } = setup();
    const user = userEvent.setup();
    await screen.findByRole('button', { name: 'Open Visible scan' });
    await user.click(tree().getByText('DNA / Purity', { exact: true }));
    await screen.findByRole('button', { name: 'Open DNA Purity' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    const openBlank = dialog.getByRole('button', { name: 'Create and open editor' });
    expect(destination(dialog)).toHaveTextContent('DNA / Purity');
    await act(() => { client.setQueryData(methodFoldersKey, folders.filter((folder) => folder.folderId !== 'nested')); });
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('No folder selected'));
    expect(openBlank).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: 'Target folders' })).getByRole('button', { name: /^Method library(?: Current| Recent)?$/u }));
    await user.click(openBlank);
    expect(newMethod).toHaveBeenCalledExactlyOnceWith({ name: 'New_Scan', methodType: 'Scan', folderId: null });
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('suggests the explicit current Clone source folder even when filters hide the source and path', async () => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], [...folders, deep]);
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    const deepRow = await cloneSource(dialog, /Deep Scan/u);
    expect(deepRow).toHaveAttribute('aria-pressed', 'false');
    expect(openClone(dialog)).toBeDisabled();
    await user.click(deepRow);
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('Third level'));
    fireEvent.change(dialog.getByRole('textbox', { name: 'Search source methods' }), { target: { value: 'Visible scan' } });
    fireEvent.change(dialog.getByRole('textbox', { name: 'Filter folder path' }), { target: { value: 'Empty' } });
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
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: 'Target folders' })).getByRole('button', { name: /^Method library Current$/u }));
    if (stageFolder) {
      await user.click(dialog.getByRole('checkbox', { name: 'Create a new folder in the selected location' }));
      fireEvent.change(dialog.getByRole('textbox', { name: 'New folder name' }), { target: { value: 'Nested QA' } });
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
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(client.getQueryState(sourceKey)?.fetchStatus).toBe('fetching'));
    expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId);
    expect(destination(dialog)).toHaveTextContent('No folder selected');
    const stage = dialog.getByRole('checkbox', { name: 'Create a new folder in the selected location' });
    expect(stage).toBeDisabled();
    expect(openClone(dialog)).toBeDisabled();
    if (chooseRoot) {
      await user.click(within(dialog.getByRole('list', { name: 'Target folders' })).getByRole('button', { name: /^Method library Current$/u }));
      expect(stage).toBeEnabled();
    }
    finish({ ...details(savedDeepScan), folderId: 'empty' });
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    expect(destination(dialog)).toHaveTextContent(chooseRoot ? 'Method library' : 'Empty folder');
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
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(api.getMethod).toHaveBeenCalledWith(savedDeepScan.methodId));
    await user.click(await cloneSource(dialog, /Visible scan/u));
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    finish(details(savedDeepScan));
    expect(destination(dialog)).not.toHaveTextContent('Third level');
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('blocks an unavailable source path rather than silently opening a Clone at root', async () => {
    const { newMethod, api } = setup(details, true, [savedDeepScan, scan], folders);
    const { user, dialog } = await begin();
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    await user.click(await cloneSource(dialog, /Deep Scan/u));
    await waitFor(() => expect(destination(dialog)).toHaveTextContent('No folder selected'));
    expect(openClone(dialog)).toBeDisabled();
    await user.click(within(dialog.getByRole('list', { name: 'Target folders' })).getByRole('button', { name: /^Method library Current$/u }));
    await waitFor(() => expect(openClone(dialog)).toBeEnabled());
    await user.click(openClone(dialog));
    expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ folderId: null }));
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);
});

describe('C1 method-library navigation and inspection', () => {
  it('moves on drop with the original library version and undoes with the returned version', async () => {
    const user = userEvent.setup();
    const row = { ...scan, libraryVersion: 7 };
    const moveMethod = vi.fn(async (_id: string, folderId: string | null, version: number) => ({ ...row, folderId, libraryVersion: version + 1 }));
    const destinations = folders.map(folder => folder.folderId === 'empty' ? { ...folder, name: 'Oligo& Melting' } : folder);
    const { open } = setup(details, true, [row], destinations, moveMethod);
    const button = await screen.findByRole('button', { name: 'Open Visible scan' });
    const target = () => tree().getByText('Oligo& Melting', { exact: true }).closest('.MuiTreeItem-content')!;
    const state = new Map<string, string>();
    const dataTransfer = {
      setDragImage: vi.fn((image: HTMLElement) => Array.from(image.querySelectorAll('span'), node => node.textContent)),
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
    fireEvent.dragStart(button, { dataTransfer });
    await waitFor(() => expect(dataTransfer.setDragImage).toHaveBeenCalled());
    expect(dataTransfer.setDragImage.mock.results.at(-1)?.value).toEqual(['Method', 'Visible scan']);
    fireEvent.dragEnter(target(), { dataTransfer });
    expect(target()).toHaveAttribute('data-drop-over', 'true');
    expect(target()).toHaveTextContent('Drop');
    expect(target().querySelector('.lucide-folder-open')).toBeInTheDocument();
    fireEvent.dragLeave(target(), { dataTransfer });
    expect(target()).not.toHaveTextContent('Drop');
    fireEvent.dragOver(target(), { dataTransfer });
    fireEvent.drop(target(), { dataTransfer });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(moveMethod).toHaveBeenCalledExactlyOnceWith(row.methodId, 'empty', 7);
    const notice = within(await screen.findByRole('region', { name: 'Notifications' }));
    expect(target()).toHaveAttribute('data-drop-success', 'true');
    expect(target()).not.toHaveTextContent('Drop');
    expect(target().querySelector('.lucide-folder-check')).toBeInTheDocument();
    expect(target().querySelector('[data-drop-success-badge]')).toHaveTextContent('+1');
    await waitFor(() => expect(target()).not.toHaveAttribute('data-drop-success'), { timeout: 3500 });
    expect(notice.getByRole('status')).toHaveTextContent('Moved "Visible scan" to "Oligo& Melting"');
    expect(notice.getByRole('button', { name: 'Open folder' })).toBeEnabled();
    await user.click(notice.getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(moveMethod).toHaveBeenLastCalledWith(row.methodId, null, 8));
    expect(moveMethod).toHaveBeenCalledTimes(2);
    await screen.findByText(/Restored "Visible scan"/u);
    expect(screen.queryByRole('button', { name: 'Undo' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close notification' }));
    expect(screen.queryByRole('region', { name: 'Notifications' })).not.toBeInTheDocument();
    expect(open).not.toHaveBeenCalled();
  });

  it('toggles all known folder branches without changing the active filtered directory', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    const nested = () => tree().queryByRole('treeitem', { name: /DNA \/ Purity/u });
    await user.click(await tree().findByText('DNA / Purity', { exact: true }));
    await findRow('Open DNA Purity');
    const search = screen.getByRole('textbox', { name: 'Search methods' });
    fireEvent.change(search, { target: { value: 'DNA' } });
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(
      expect.objectContaining({ Query: 'DNA', FolderOnly: true, FolderId: 'nested' }),
    ));
    await user.click(cell(await findRow('Open DNA Purity')));
    expect(await inspector().findByRole('heading', { name: dna.name })).toBeInTheDocument();
    const reads = vi.mocked(api.browseLibrary!).mock.calls.length;
    const branch = tree().getByText('Biochemistry').closest('.MuiTreeItem-content')!;
    expect(branch.querySelector('.lucide-folder-open')).toBeInTheDocument();
    const collapse = screen.getByRole('button', { name: 'Collapse all folders' });
    collapse.focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(nested()).not.toBeInTheDocument());
    expect(tree().getByText('Biochemistry', { exact: true })).toBeVisible();
    expect(branch.querySelector('.lucide-folder')).toBeInTheDocument();
    expect(path().getByRole('button', { name: /DNA \/ Purity/u })).toHaveAttribute('aria-current', 'location');
    expect(search).toHaveValue('DNA');
    expect(inspector().getByRole('heading', { name: dna.name })).toBeVisible();
    const expand = screen.getByRole('button', { name: 'Expand all folders' });
    expect(expand).toHaveFocus();
    await user.keyboard(' ');
    await waitFor(() => expect(nested()).toHaveAttribute('aria-selected', 'true'));
    expect(api.browseLibrary).toHaveBeenCalledTimes(reads);
  });

  it('omits the grouped control when the ready folder tree contains only leaves', async () => {
    setup(details, true, [scan], folders.filter(folder => folder.parentFolderId === null));
    expect(await tree().findByText('Biochemistry', { exact: true })).toBeVisible();
    expect(screen.queryByRole('button', { name: /(?:Expand|Collapse) all folders/u })).not.toBeInTheDocument();
  });

  it('keeps the actual sortable table headers with zero filtered rows and preserves folder context', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    const results = () => within(screen.getByRole('region', { name: 'Method list' }));
    await user.click(await tree().findByText('Biochemistry', { exact: true }));
    expect(await results().findByRole('button', { name: 'Open DNA Purity' })).toBeInTheDocument();
    const search = screen.getByRole('textbox', { name: 'Search methods' });
    fireEvent.change(search, { target: { value: 'M-999' } });
    expect(await results().findByText('No matching methods found.')).toHaveAttribute('role', 'status');
    expect(results().queryByRole('alert')).not.toBeInTheDocument();
    expect(inspector().getByText('No method selected')).toBeInTheDocument();
    const filteredGrid = within(await results().findByRole('grid', { name: 'Method library list' }));
    const headers = filteredGrid.getAllByRole('columnheader');
    expect(headers.filter(header => header.hasAttribute('aria-sort'))).toHaveLength(1);
    expect(filteredGrid.getByRole('button', { name: 'Sort by Name' }).closest('[role="columnheader"]')).toHaveAttribute('aria-sort', 'ascending');
    expect(filteredGrid.queryAllByRole('gridcell')).toHaveLength(0);
    expect(results().queryByRole('button', { name: 'Open folder DNA / Purity' })).not.toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toBeInTheDocument();

    const modifiedHeader = filteredGrid.getByRole('button', { name: 'Sort by Last modified' }).closest<HTMLElement>('[role="columnheader"]')!;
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
    const sortedButton = await results().findByRole('button', { name: 'Sort by Last modified' });
    expect(sortedButton).toHaveAttribute('aria-pressed', 'true');
    expect(sortedButton.closest('[role="columnheader"]')).toHaveAttribute('aria-sort', 'ascending');
    expect(results().getByRole('button', { name: 'Sort by Name' }).closest('[role="columnheader"]')).not.toHaveAttribute('aria-sort');
    expect(await results().findByText('No matching methods found.')).toBeInTheDocument();
    expect(results().queryByText('No Rows To Show')).not.toBeInTheDocument();

    expect(screen.queryByRole('button', { name: 'Cards' })).not.toBeInTheDocument();
    expect(filteredGrid.getAllByRole('columnheader')).toHaveLength(8);
    await user.click(results().getByRole('button', { name: 'Clear filters' }));
    expect(search).toHaveValue('');
    expect(search).toHaveFocus();
    expect(await results().findByRole('button', { name: 'Open DNA Purity' })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');

    await user.click(tree().getByText('Empty folder', { exact: true }));
    expect(await results().findByText('No methods in this folder.')).toBeInTheDocument();
    expect(results().getByRole('grid')).toBeInTheDocument();
    expect(results().queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument();
  }, 15_000);

  it('does not show a no-match action while a filtered request is pending or failed', async () => {
    const mock = setup().api.browseLibrary!;
    const browse = vi.mocked(mock).getMockImplementation()!;
    let rejectLookup!: (reason: Error) => void;
    const waiting = new Promise<never>((_, reject) => { rejectLookup = reject; });
    vi.mocked(mock).mockImplementation(query => query.Query === 'wait then fail' ? waiting : browse(query));
    const results = () => within(screen.getByRole('region', { name: 'Method list' }));
    expect(await results().findByRole('button', { name: 'Open DNA Purity' })).toBeInTheDocument();
    fireEvent.change(screen.getByRole('textbox', { name: 'Search methods' }), { target: { value: 'wait then fail' } });
    expect(await results().findByText('Loading method library…')).toBeInTheDocument();
    expect(results().queryByText('No matching methods found.')).not.toBeInTheDocument();
    expect(results().queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument();
    rejectLookup(new Error('fixture lookup failed'));
    expect(await results().findByRole('alert')).toHaveTextContent('Failed to load method library');
    expect(results().queryByText('No matching methods found.')).not.toBeInTheDocument();
  });

  it('opens a separate, non-submittable .wlmx mode and preserves the pending blank setup on return', async () => {
    const user = userEvent.setup();
    const { api, newMethod } = setup();
    await screen.findByRole('button', { name: 'Open Visible scan' });
    await user.click(tree().getByText('DNA / Purity', { exact: true }));
    await screen.findByRole('button', { name: 'Open DNA Purity' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const element = await screen.findByRole('dialog', { name: 'New method' });
    const dialog = within(element);
    const blank = dialog.getByRole('button', { name: 'Blank method' });
    const destination = () => dialog.getByText(/Save to:.*DNA \/ Purity \/ Staged QA/u);
    expect(blank).toHaveAttribute('aria-pressed', 'true');
    const blankName = dialog.getByRole('textbox', { name: 'Method name' });
    fireEvent.change(blankName, { target: { value: 'Unsaved blank' } });
    fireEvent.change(dialog.getByRole('textbox', { name: 'Description (optional)' }), { target: { value: 'Keep this description' } });
    await user.click(dialog.getByRole('checkbox', { name: 'Create a new folder in the selected location' }));
    fireEvent.change(dialog.getByRole('textbox', { name: 'New folder name' }), { target: { value: 'Staged QA' } });
    expect(destination()).toBeVisible();
    expect(dialog.getByRole('button', { name: 'Create and open editor' })).toBeEnabled();

    const reads = vi.mocked(api.getMethod).mock.calls.length;
    const lists = vi.mocked(api.browseLibrary!).mock.calls.length;
    const importMode = dialog.getByRole('button', { name: /^Import \.wlmx$/u });
    importMode.focus();
    await user.keyboard('{Enter}');
    expect(importMode).toHaveFocus();
    expect(importMode).toHaveAttribute('aria-pressed', 'true');
    const panel = within(dialog.getByRole('region', { name: 'Import method file' }));
    expect(panel.getByText('File type: .wlmx')).toBeVisible();
    expect(panel.getByText('Importing .wlmx is not yet supported: file format and version verification are pending.')).toBeVisible();
    const submit = dialog.getByRole('button', { name: /^Import method$/u });
    expect(submit).toBeDisabled();
    expect(submit).toHaveAttribute('type', 'button');
    expect(submit).toHaveAccessibleDescription('Importing .wlmx is not yet supported: file format and version verification are pending.');
    expect(dialog.queryByRole('textbox')).not.toBeInTheDocument();
    expect(dialog.queryByText(/Save to:/u)).not.toBeInTheDocument();
    expect(element.querySelector('input[type="file"], [draggable="true"]')).toBeNull();
    expect(element.querySelector('button[type="submit"]')).toBeNull();
    fireEvent.submit(element);
    await user.keyboard('{Enter}');
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    expect(api.browseLibrary).toHaveBeenCalledTimes(lists);

    await user.click(blank);
    expect(dialog.getByRole('textbox', { name: 'Method name' })).toHaveValue('Unsaved blank');
    expect(dialog.getByRole('textbox', { name: 'Description (optional)' })).toHaveValue('Keep this description');
    expect(dialog.getByRole('checkbox', { name: 'Create a new folder in the selected location' })).toBeChecked();
    expect(dialog.getByRole('textbox', { name: 'New folder name' })).toHaveValue('Staged QA');
    expect(destination()).toBeVisible();
    await user.click(importMode);
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog', { name: 'New method' })).not.toBeInTheDocument();
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('leaves the existing Clone draft source and metadata intact after visiting .wlmx', async () => {
    const user = userEvent.setup();
    const { api, newMethod } = setup();
    await screen.findByRole('button', { name: 'Open Visible scan' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const element = await screen.findByRole('dialog', { name: 'New method' });
    const dialog = within(element);
    const cloneMode = dialog.getByRole('button', { name: 'Clone existing' });
    const importMode = dialog.getByRole('button', { name: /^Import \.wlmx$/u });
    await user.click(cloneMode);
    const sources = within(dialog.getByRole('list', { name: 'Clone sources' }));
    await user.click(await sources.findByRole('button', { name: /Visible scan/u }));
    const name = dialog.getByRole('textbox', { name: 'Method name' });
    fireEvent.change(name, { target: { value: 'Unchanged Clone' } });
    fireEvent.change(dialog.getByRole('textbox', { name: 'Description (optional)' }), { target: { value: 'Keep clone notes' } });
    await waitFor(() => expect(dialog.getByRole('button', { name: 'Clone and open editor' })).toBeEnabled());

    const reads = vi.mocked(api.getMethod).mock.calls.length;
    const lists = vi.mocked(api.browseLibrary!).mock.calls.length;
    await user.click(importMode);
    expect(dialog.queryByRole('list', { name: 'Clone sources' })).not.toBeInTheDocument();
    expect(dialog.getByRole('button', { name: /^Import method$/u })).toBeDisabled();
    fireEvent.submit(element);
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    expect(api.browseLibrary).toHaveBeenCalledTimes(lists);

    await user.click(cloneMode);
    expect(await within(dialog.getByRole('list', { name: 'Clone sources' })).findByRole('button', { name: /Visible scan/u }))
      .toHaveAttribute('aria-pressed', 'true');
    expect(dialog.getByRole('textbox', { name: 'Method name' })).toHaveValue('Unchanged Clone');
    expect(dialog.getByRole('textbox', { name: 'Description (optional)' })).toHaveValue('Keep clone notes');
    const clone = dialog.getByRole('button', { name: 'Clone and open editor' });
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
    await screen.findByRole('button', { name: 'Open Clone source 01' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const d = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.click(d.getByRole('button', { name: 'Clone existing' }));
    const list = within(d.getByRole('list', { name: 'Clone sources' }));
    expect(await list.findByRole('button', { name: /Clone source 25/u })).toBeVisible();
    expect(list.queryByRole('button', { name: /Clone source 26/u })).not.toBeInTheDocument();
    const detailsRead = vi.mocked(api.getMethod).mock.calls.length;
    const next = d.getByRole('button', { name: 'Next clone sources page' });
    next.focus();
    await user.keyboard('{Enter}');
    const last = await list.findByRole('button', { name: /Clone source 26/u });
    expect(api.getMethod).toHaveBeenCalledTimes(detailsRead);
    await waitFor(() => expect(last).toHaveFocus());
    await user.keyboard('{Enter}');
    const name = d.getByRole('textbox', { name: 'Method name' });
    fireEvent.change(name, { target: { value: 'New clone outside the filter' } });
    await user.click(d.getByRole('checkbox', { name: 'Create a new folder in the selected location' }));
    fireEvent.change(d.getByRole('textbox', { name: 'New folder name' }), { target: { value: 'Staged clone folder' } });
    fireEvent.change(d.getByRole('textbox', { name: 'Search source methods' }), { target: { value: 'Clone source 01' } });
    expect(await list.findByRole('button', { name: /Clone source 01/u })).not.toHaveAttribute('aria-pressed', 'true');
    expect(d.getByText(/Source: Clone source 26/u)).toBeVisible();
    expect(name).toHaveValue('New clone outside the filter');
    expect(d.getByRole('textbox', { name: 'New folder name' })).toHaveValue('Staged clone folder');
    await user.click(d.getByRole('button', { name: 'Clone and open editor' }));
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
    await screen.findByRole('button', { name: 'Open Clone source 01' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const d = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.click(d.getByRole('button', { name: 'Clone existing' }));
    const sources = within(d.getByRole('list', { name: 'Clone sources' }));
    await sources.findByRole('button', { name: /Clone source 25/u });
    await user.click(d.getByRole('button', { name: 'Next clone sources page' }));
    expect(await sources.findByRole('button', { name: /Clone source 26/u })).toBeVisible();
    const lastRead = vi.mocked(api.getMethod).mock.calls.length;
    methods.pop();
    await act(async () => { await client.invalidateQueries({ queryKey: ['methods', 'list', 'clone-sources'] }); });
    expect(await sources.findByRole('button', { name: /Clone source 01/u })).toBeVisible();
    expect(sources.queryByRole('button', { name: /Clone source 26/u })).not.toBeInTheDocument();
    expect(vi.mocked(api.getMethod)).toHaveBeenCalledTimes(lastRead);
    expect(d.getByRole('button', { name: 'Clone and open editor' })).toBeDisabled();
    expect(api.create).not.toHaveBeenCalled();
  }, 15_000);

  it('moves focus within enabled clone sources without selecting or fetching until keyboard activation', async () => {
    const user = userEvent.setup();
    const first = { ...scan, methodId: 'first', name: 'A Scan', methodCode: 'M-010' };
    const unavailable = { ...scan, methodId: 'unavailable', name: 'B Future', methodCode: 'M-011', methodType: 'Future' };
    const second = { ...scan, methodId: 'second', name: 'C Scan', methodCode: 'M-012', description: 'Second source' };
    const last = { ...scan, methodId: 'last', name: 'D Scan', methodCode: 'M-013' };
    const { api, newMethod } = setup(details, true, [first, unavailable, second, last]);
    await screen.findByRole('button', { name: 'Open A Scan' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    const sources = within(dialog.getByRole('list', { name: 'Clone sources' }));
    const a = await sources.findByRole('button', { name: /A Scan/u });
    const b = sources.getByRole('button', { name: /B Future/u });
    const c = sources.getByRole('button', { name: /C Scan/u });
    const d = sources.getByRole('button', { name: /D Scan/u });
    expect(b).toHaveAttribute('aria-disabled', 'true');
    const search = dialog.getByRole('textbox', { name: 'Search source methods' });
    const name = dialog.getByRole('textbox', { name: 'Method name' });
    const description = dialog.getByRole('textbox', { name: 'Description (optional)' });
    const open = dialog.getByRole('button', { name: 'Clone and open editor' });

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
    fireEvent.change(name, { target: { value: 'Manual clone title' } });
    fireEvent.change(description, { target: { value: 'Manual notes' } });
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
    await screen.findByRole('button', { name: 'Open Visible scan' });
    await user.click(screen.getByRole('button', { name: 'New method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    await user.click(dialog.getByRole('button', { name: 'Clone existing' }));
    const sources = within(dialog.getByRole('list', { name: 'Clone sources' }));
    await user.click(await sources.findByRole('button', { name: /Visible scan/u }));
    const open = dialog.getByRole('button', { name: 'Clone and open editor' });
    await waitFor(() => expect(open).toBeEnabled());
    const reads = vi.mocked(api.getMethod).mock.calls.length;

    const search = dialog.getByRole('textbox', { name: 'Search source methods' });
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
    expect(await sources.findByText('No matching methods.')).toBeInTheDocument();
    await user.keyboard('{Home}{ArrowDown}{End}{Enter}');
    expect(search).toHaveFocus();
    expect(dialog.getByRole('textbox', { name: 'Method name' })).toHaveValue('Visible scan_Copy');
    expect(open).toBeEnabled();
    expect(api.getMethod).toHaveBeenCalledTimes(reads);
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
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
    await user.click(await tree().findByRole('treeitem', { name: /All methods/ }));
    const menu = async () => {
      await user.click(await screen.findByRole('button', { name: 'More actions for DNA Purity' }));
      await user.click(screen.getByRole('menuitem', { name: 'Clone as new method' }));
      return within(await screen.findByRole('dialog', { name: 'New method' }));
    };
    let dialog = await menu();
    await user.click(dialog.getByRole('button', { name: 'Cancel' }));
    expect(newMethod).not.toHaveBeenCalled();
    expect(api.create).not.toHaveBeenCalled();

    dialog = await menu();
    expect(await dialog.findByText(/M-001 · r1 · Scanning Quant · Lambda 365\+/)).toBeInTheDocument();
    const accept = dialog.getByRole('button', { name: 'Clone and open editor' });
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
    ['missing exact projection', details(dna), /full precision data/],
    ['stale draft version', { ...details(dna), draftVersion: 2 }, /Source draft changed or is unavailable/],
    ['unprojected accessory decimals', { ...details(dna), scanningQuantDecimalText: {
      startWavelengthNm: '400', endWavelengthNm: '200', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260',
    }, configuration: { ...details(dna).configuration, accessories: { sipper: { enabled: true, pumpSpeedRpm: 25 } } } },
    /not yet cloneable or lack verified precision/],
  ])('does not open a Scanning Quant clone when %s', async (_, detail, warning) => {
    const user = userEvent.setup();
    const { newMethod } = setup(row => row === dna ? detail : details(row));
    await user.click(await tree().findByRole('treeitem', { name: /All methods/ }));
    await user.click(await screen.findByRole('button', { name: 'More actions for DNA Purity' }));
    await user.click(screen.getByRole('menuitem', { name: 'Clone as new method' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(await dialog.findByText(warning)).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Clone and open editor' })).toBeDisabled();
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
      await user.click(await tree().findByRole('treeitem', { name: /All methods/ }));
      await user.click(await screen.findByRole('button', { name: 'More actions for Thermal reference' }));
      await user.click(screen.getByRole('menuitem', { name: 'Clone as new method' }));
      const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
      const open = dialog.getByRole('button', { name: 'Clone and open editor' });
      if (variant === 'complete' || sparse) {
        if (sparse) expect(await dialog.findByText(/Fill in blank fields before saving/)).toBeInTheDocument();
        await waitFor(() => expect(open).toBeEnabled());
        await user.click(open);
        expect(newMethod).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
          thermalDecimalText: projection, configuration: detail.configuration,
          origin: { operation: 'Clone', sourceMethodId: 'thermal', sourceDraftVersion: 1 },
        }));
      } else {
        const reason = variant === 'dormant accessory' ? /not yet cloneable or lack verified precision/ : /full precision data/;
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
        methodType: 'Scan', schemaVersion: 1, instrumentModel: 'Lambda 365',
        referenceAcquisition: {
          startWavelengthNm: 210.25, endWavelengthNm: 600, intervalNm: 0.5, speedNmPerMin: 120,
          slitBandwidthNm: 2, measurementMode: 'E1', lampSwitchWavelengthNm: null,
          uvLampEnabled: true, visibleLampEnabled: false,
        },
      },
    });
    await userEvent.click(cell(await findRow('Open Visible scan')));
    expect(await inspector().findByText('Lambda 365')).toBeInTheDocument();
    expect(inspector().getByText('210.25–600 nm')).toBeInTheDocument();
    expect(inspector().getByText('E1')).toBeInTheDocument();
  });
  it('synchronizes quick views, true library totals, folder scope, breadcrumb, and empty views', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    expect(await tree().findByRole('treeitem', { name: /All methods/ })).toHaveAttribute('aria-selected', 'true');
    expect(await inspector().findByText('Lambda 365+')).toBeInTheDocument();
    expect(inspector().getByText('260 nm')).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /Biochemistry/ })).toHaveAttribute('aria-description', '1 methods');
    expect(path().getByText('All methods')).toHaveAttribute('aria-current', 'location');

    await user.click(tree().getByText('Favorites', { exact: true }));
    expect(await screen.findByText(/No favorite methods yet/)).toBeInTheDocument();
    expect(inspector().queryByText('260 nm')).not.toBeInTheDocument();
    await user.click(tree().getByText('All methods', { exact: true }));
    await user.click(await screen.findByRole('button', { name: 'Favorite DNA Purity' }));
    await screen.findByRole('button', { name: 'Remove favorite DNA Purity' });
    await user.click(tree().getByText('Favorites', { exact: true }));
    expect(tree().getByRole('treeitem', { name: /^Favorites/ })).toHaveAttribute('aria-description', '1 methods');
    await waitFor(async () => expect(await findRow('Open DNA Purity')).toHaveAttribute('aria-selected', 'true'));
    expect(screen.queryByRole('button', { name: 'Open Visible scan' })).not.toBeInTheDocument();

    await user.click(tree().getByText('Biochemistry', { exact: true }));
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');
    expect(await findRow('Open DNA Purity')).toBeInTheDocument();
    expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({ FolderId: 'science', IncludeDescendants: true }));
    await user.click(tree().getByText('DNA / Purity'));
    expect(await path().findByRole('button', { name: /DNA \/ Purity/ })).toHaveAttribute('aria-current', 'location');
    fireEvent.change(screen.getByRole('textbox', { name: 'Search methods' }), { target: { value: 'bad query' } });
    await waitFor(() => expect(api.list).toHaveBeenCalledWith('bad query'), { timeout: 4000 });
    expect(await screen.findByText('No matching methods found.', {}, { timeout: 4000 })).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toHaveAttribute('aria-description', '1 methods');
    expect(tree().getByRole('treeitem', { name: /All methods/ })).toHaveTextContent('2');
    await user.click(within(screen.getByRole('region', { name: 'Method list' })).getByRole('button', { name: 'Clear filters' }));
    await user.click(await screen.findByRole('button', { name: 'Favorites only' }));
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      FolderOnly: true, FolderId: 'nested', FavoritesOnly: true, Page: 0,
    })));

    await user.click(tree().getByText('Empty folder', { exact: true }));
    await user.click(await screen.findByRole('button', { name: 'Favorites only' }));
    expect(await screen.findByText('No methods in this folder.')).toBeInTheDocument();
    expect(inspector().getByText('No method selected')).toBeInTheDocument();
  }, 15000);

  it('filters by lifecycle independently from publication and displays the method version', async () => {
    const user = userEvent.setup();
    const { api } = setup(details, true, [{ ...scan, lifecycleStatus: 'approved', methodVersion: 3, draftVersion: 7 }]);
    const results = within(screen.getByRole('region', { name: 'Method list' }));
    expect(await results.findByText('Approved')).toBeVisible();
    expect(results.getByText('v3')).toBeVisible();
    screen.getByRole('combobox', { name: 'Filter by status' }).focus();
    await user.keyboard('{Enter}');
    (await screen.findByRole('option', { name: 'Approved' })).focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      LifecycleStatus: 'approved', Status: undefined,
    })));
  });

  it('keeps combined folder filters scoped to methods in the subtree and restores the folder on reset', async () => {
    const user = userEvent.setup();
    const { api } = setup(details, true, [dna, { ...scan, folderId: 'science' }]);
    const results = () => within(screen.getByRole('region', { name: 'Method list' }));
    const childName = 'Open folder DNA / Purity';

    await user.click(await tree().findByText('Biochemistry', { exact: true }));
    expect(await results().findByRole('button', { name: 'Open DNA Purity' })).toBeInTheDocument();
    expect(inspector().getByRole('heading', { name: 'DNA Purity' })).toBeInTheDocument();
    await user.click(await results().findByRole('button', { name: 'Favorite Visible scan' }));
    await results().findByRole('button', { name: 'Remove favorite Visible scan' });
    await user.click(screen.getByRole('button', { name: 'Favorites only' }));
    screen.getByRole('combobox', { name: 'Method type' }).focus();
    await user.keyboard('{Enter}');
    (await screen.findByRole('option', { name: 'Scan' })).focus();
    await user.keyboard('{Enter}');
    screen.getByRole('combobox', { name: 'Filter by status' }).focus();
    await user.keyboard('{Enter}');
    for (const name of ['Unlocked', 'Locked', 'Reviewed', 'Approved']) {
      expect(await screen.findByRole('option', { name })).not.toHaveAttribute('aria-disabled', 'true');
    }
    expect(await screen.findByRole('option', { name: 'Draft' })).toBeEnabled();
    screen.getByRole('option', { name: 'Unpublished' }).focus();
    await user.keyboard('{Enter}');
    fireEvent.change(screen.getByRole('textbox', { name: 'Search methods' }), { target: { value: ' M-002 ' } });

    await waitFor(() => expect(api.browseLibrary).toHaveBeenLastCalledWith(expect.objectContaining({
      Query: 'M-002', SearchMetadata: true, FolderOnly: true, FolderId: 'science', MethodType: 'Scan', Status: 'draft',
      FavoritesOnly: true, Page: 0,
    })));
    expect(await results().findByRole('button', { name: 'Open Visible scan' })).toBeInTheDocument();
    expect(results().queryByRole('button', { name: childName })).not.toBeInTheDocument();
    expect(inspector().getByRole('heading', { name: 'Visible scan' })).toBeInTheDocument();
    expect(tree().getByRole('treeitem', { name: /DNA \/ Purity/ })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');

    fireEvent.change(screen.getByRole('textbox', { name: 'Search methods' }), { target: { value: 'M-999' } });
    expect(await results().findByText('No matching methods found.')).toBeInTheDocument();
    expect(results().queryByRole('button', { name: childName })).not.toBeInTheDocument();
    expect(inspector().getByText('No method selected')).toBeInTheDocument();

    await user.click(results().getByRole('button', { name: 'Clear filters' }));
    expect(await results().findByRole('button', { name: 'Open DNA Purity' })).toBeInTheDocument();
    expect(results().getByRole('button', { name: 'Open Visible scan' })).toBeInTheDocument();
    expect(path().getByRole('button', { name: /Biochemistry/ })).toHaveAttribute('aria-current', 'location');
    expect(screen.getByRole('textbox', { name: 'Search methods' })).toHaveValue('');
    expect(screen.getByRole('button', { name: 'Favorites only' })).toHaveAttribute('aria-pressed', 'false');
  }, 15000);

  it('focuses and selects without opening, activates via Enter and double-click, and keeps the context menu in sync', async () => {
    const user = userEvent.setup();
    const { open } = setup();
    const visible = await findRow('Open Visible scan');
    await user.click(cell(visible));
    await waitFor(() => expect(visible).toHaveAttribute('aria-selected', 'true'));
    expect(await inspector().findByText('Lambda 35 Peak')).toBeInTheDocument();

    cell(visible).focus();
    await user.keyboard(' ');
    expect(open).not.toHaveBeenCalled();

    await user.keyboard('{Enter}');
    expect(open).toHaveBeenCalledExactlyOnceWith({ methodId: scan.methodId, name: scan.name });
    const dnaRow = await findRow('Open DNA Purity');
    fireEvent.contextMenu(cell(dnaRow), { clientX: 100, clientY: 120 });
    expect(await screen.findByRole('menuitem', { name: 'Open method' })).toBeInTheDocument();
    await waitFor(() => expect(dnaRow).toHaveAttribute('aria-selected', 'true'));
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());

    await user.click(screen.getByRole('button', { name: 'Close details' }));
    expect(screen.queryByLabelText('Method details')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Details' }));
    expect(inspector().getByRole('heading', { name: dna.name })).toBeInTheDocument();

    await user.dblClick(cell(dnaRow));
    await waitFor(() => expect(open).toHaveBeenLastCalledWith({ methodId: dna.methodId, name: dna.name }));
    cell(dnaRow).focus();
    await user.keyboard('{Shift>}{F10}{/Shift}');
    expect(await screen.findByRole('menuitem', { name: 'Open method' })).toBeInTheDocument();
    await user.click(screen.getByRole('menuitem', { name: 'Open method' }));
    expect(open).toHaveBeenCalledTimes(3);
  }, 15000);
  it('copies the visible method, toggles its favorite from the menu and opens Clone with that source', async () => {
    const user = userEvent.setup();
    const { api } = setup();
    await inspector().findByRole('heading', { name: dna.name });
    await user.click(inspector().getByRole('button', { name: 'Copy method name' }));
    expect(await navigator.clipboard.readText()).toBe(dna.name);
    await user.click(screen.getByRole('button', { name: 'More actions for DNA Purity' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Add to favorites' }));
    expect(api.setFavorite).toHaveBeenCalledWith(dna.methodId, true);
    expect(await inspector().findByRole('button', { name: 'Remove from favorites' })).toHaveAttribute('aria-pressed', 'true');
    await user.click(inspector().getByRole('button', { name: 'Clone' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'New method' }));
    expect(await dialog.findByText(dna.name)).toBeInTheDocument();
    expect(api.create).not.toHaveBeenCalled();
  });

  it('does not promote anonymous local favorites or send a favorite write without a server owner', async () => {
    const user = userEvent.setup();
    localStorage.setItem('flow-pilot-method-favorites', JSON.stringify([dna.methodId]));
    try {
      const { api } = setup(details, false);
      const favorite = await screen.findByRole('button', { name: 'Favorite DNA Purity' });
      expect(favorite).toHaveAttribute('aria-pressed', 'false');
      await user.click(favorite);
      await user.click(tree().getByText('Favorites', { exact: true }));
      expect(await screen.findByRole('button', { name: 'Remove favorite DNA Purity' })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Open Visible scan' })).not.toBeInTheDocument();
      await user.click(inspector().getByRole('button', { name: 'Remove from favorites' }));
      expect(await screen.findByText('No favorite methods yet.')).toBeInTheDocument();
      expect(api.setFavorite).not.toHaveBeenCalled();
      expect(localStorage.getItem('flow-pilot-method-favorites')).toBe(JSON.stringify([dna.methodId]));
    } finally {
      localStorage.removeItem('flow-pilot-method-favorites');
    }
  });

  it('invalidates draftVersion-keyed inspector cache entries after moving a method', async () => {
    const user = userEvent.setup();
    const dnaRow = { ...dna, libraryVersion: 1 };
    const scanRow = { ...scan, libraryVersion: 1 };
    const moveMethod = vi.fn(async (id: string, folderId: string | null) => ({
      ...(id === dna.methodId ? dnaRow : scanRow),
      folderId,
      libraryVersion: 2,
    }));
    const { api, client } = setup(
      (row) => details(row.methodId === dna.methodId ? dna : scan),
      true,
      [dnaRow, scanRow],
      folders,
      moveMethod,
    );
    api.getMethodArchivePreview = vi.fn(async () => ({
      methodId: dna.methodId,
      name: dna.name,
      hasPublishedRevisions: false,
      activeReferenceCount: 0,
    })) as unknown as MethodApiClient['getMethodArchivePreview'];
    api.archiveMethod = vi.fn(async () => ({ ...dnaRow, libraryVersion: 3 })) as unknown as MethodApiClient['archiveMethod'];

    await inspector().findByRole('heading', { name: dna.name });
    const targetInspectorKey = ['methods', 'library-inspector', dna.methodId, dna.draftVersion] as const;
    const otherInspectorKey = ['methods', 'library-inspector', scan.methodId, scan.draftVersion] as const;
    client.setQueryData(otherInspectorKey, details(scan));
    const invalidateSpy = vi.spyOn(client, 'invalidateQueries');

    // Move DNA Purity via menu dialog.
    await user.click(await screen.findByRole('button', { name: 'More actions for DNA Purity' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Move' }));
    const moveDialog = within(await screen.findByRole('dialog', { name: 'Move method' }));
    await user.click(moveDialog.getByText('Method library / Empty folder'));
    await user.click(moveDialog.getByRole('button', { name: 'Move' }));

    await waitFor(() => {
      expect(moveMethod).toHaveBeenCalledWith(dna.methodId, 'empty', 1);
      expect(invalidateSpy).toHaveBeenCalledWith({
        queryKey: ['methods', 'library-inspector', dna.methodId],
      });
    });
    expect(client.getQueryState(otherInspectorKey)?.isInvalidated).toBe(false);
    expect(client.getQueryState(targetInspectorKey)).toBeDefined();
  });

});
