import { useState } from 'react';
import {
  Alert, Box, Button, Card, Chip, Dialog, DialogActions, DialogContent, DialogTitle, IconButton, Menu, MenuItem, Stack,
  Table, TableBody, TableCell, TableHead, TableRow, TableSortLabel, TextField,
  ToggleButton, ToggleButtonGroup, Typography,
} from '@mui/material';
import AddOutlinedIcon from '@mui/icons-material/AddOutlined';
import ChevronLeftOutlinedIcon from '@mui/icons-material/ChevronLeftOutlined';
import CloseOutlinedIcon from '@mui/icons-material/CloseOutlined';
import DescriptionOutlinedIcon from '@mui/icons-material/DescriptionOutlined';
import MoreHorizOutlinedIcon from '@mui/icons-material/MoreHorizOutlined';
import StarBorderOutlinedIcon from '@mui/icons-material/StarBorderOutlined';
import StarOutlinedIcon from '@mui/icons-material/StarOutlined';
import ViewListOutlinedIcon from '@mui/icons-material/ViewListOutlined';
import GridViewOutlinedIcon from '@mui/icons-material/GridViewOutlined';
import VerticalSplitOutlinedIcon from '@mui/icons-material/VerticalSplitOutlined';
import FolderOutlinedIcon from '@mui/icons-material/FolderOutlined';
import { SimpleTreeView } from '@mui/x-tree-view/SimpleTreeView';
import { TreeItem } from '@mui/x-tree-view/TreeItem';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodSummary } from './methodApi';
import { methodTypeLabel, methodTypeLabels } from './methodTypes';
import type { NewMethodDraft } from './methodEditorStore';
import { NewMethodDialog } from './NewMethodDialog';
import { folderChain, folderPath, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { readFavoriteMethods, rememberFolder, writeFavoriteMethods, type FolderId } from './methodFolderPreferences';

export const methodsListKey = ['methods', 'list'] as const;
const foldersListKey = ['methods', 'folders'] as const;
const emptyFolders: MethodFolder[] = [];
const rootTreeId = 'method-folder-root';
const methodDate = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'short' });
const entryNameStyle = {
  textAlign: 'left', justifyContent: 'flex-start', maxWidth: '100%', minWidth: 0, px: 0.25,
  color: 'text.primary', overflowWrap: 'anywhere', fontWeight: 600,
  '& .MuiButton-startIcon': { ml: 0, color: 'primary.main' },
} as const;
const entryFocusStyle = {
  cursor: 'pointer',
  '&:focus-visible': { outline: '2px solid var(--wb-focus)', outlineOffset: '-2px' },
} as const;
const cardStyle = { ...entryFocusStyle, p: 1.25, display: 'grid', minWidth: 0, gap: 0.5 };
const tableStyle = {
  tableLayout: 'fixed', fontVariantNumeric: 'tabular-nums',
  '& .MuiTableCell-root': { px: 1, py: 0.5, overflowWrap: 'anywhere' },
  '& .MuiTableCell-head': { bgcolor: 'var(--wb-subtle)', fontWeight: 600 },
  '& .MuiTableRow-hover': entryFocusStyle,
  '& .method-library-modified': { width: 145 },
  '& .method-library-wide': { width: '11%' },
  '& .method-library-compact': { display: 'none' },
  '@container method-results (max-width: 755px)': {
    '& .method-library-wide': { display: 'none' },
    '& .method-library-compact': { display: 'flex' },
    '& .method-library-modified': { width: 'clamp(80px, 24cqw, 138px)' },
  },
} as const;

type SortKey = 'name' | 'type' | 'status' | 'version' | 'modified';
const sortLabels: Record<SortKey, string> = {
  name: '名称', type: '类型', status: '状态', version: '版本', modified: '最后修改',
};
const version = (row: WavelengthScanMethodSummary) =>
  row.latestPublishedRevisionNumber == null ? `r${row.draftVersion}` : `V${row.latestPublishedRevisionNumber} / r${row.draftVersion}`;

function draftStatus(row: WavelengthScanMethodSummary) {
  if (row.latestPublishedRevisionNumber == null) return '未发布';
  return row.hasUnpublishedChanges ? '草稿已修改' : '已发布';
}

type Operation =
  | { kind: 'createFolder' }
  | { kind: 'renameFolder' | 'moveFolder'; folder: MethodFolder }
  | { kind: 'moveMethod'; method: WavelengthScanMethodSummary };

const titles: Record<Operation['kind'], string> = {
  createFolder: '新建文件夹', renameFolder: '重命名文件夹', moveFolder: '移动文件夹', moveMethod: '移动方法',
};

export interface MethodLibraryWorkspaceProps {
  api: MethodApiClient;
  dense?: boolean;
  onOpenMethod: (method: { methodId: string; name: string }) => void;
  onNewMethod: (draft: NewMethodDraft) => void;
}

export function MethodLibraryWorkspace({ api, dense = false, onOpenMethod, onNewMethod }: MethodLibraryWorkspaceProps) {
  const client = useQueryClient();
  const [search, setSearch] = useState('');
  const [type, setType] = useState('');
  const [status, setStatus] = useState('');
  const [global, setGlobal] = useState(false);
  const [view, setView] = useState<'table' | 'cards'>('table');
  const [sort, setSort] = useState<{ field: SortKey; direction: 'asc' | 'desc' }>({ field: 'name', direction: 'asc' });
  const [favorites, setFavorites] = useState(readFavoriteMethods);
  const [onlyFavorites, setOnlyFavorites] = useState(false);
  const [activeFolder, setActiveFolder] = useState<FolderId>(null);
  const [expanded, setExpanded] = useState([rootTreeId]);
  const [foldersOpen, setFoldersOpen] = useState(true);
  const [detailsOpen, setDetailsOpen] = useState(true);
  const [detailId, setDetailId] = useState<string>();
  const [detailFolderId, setDetailFolderId] = useState<string>();
  const [menu, setMenu] = useState<{ anchor: HTMLElement; method?: WavelengthScanMethodSummary; folder?: MethodFolder }>();
  const [newOpen, setNewOpen] = useState(false);
  const [operation, setOperation] = useState<Operation>();
  const [destination, setDestination] = useState<FolderId>();
  const [destinationFilter, setDestinationFilter] = useState('');
  const [showPath, setShowPath] = useState(false);
  const [folderName, setFolderName] = useState('');
  const [actionError, setActionError] = useState('');
  const [working, setWorking] = useState(false);
  const query = search.trim();
  const listQuery = useQuery({ queryKey: [...methodsListKey, query], queryFn: () => api.list(query || undefined) });
  const hasFolders = Boolean(api.listFolders);
  const folderQuery = useQuery({
    queryKey: foldersListKey,
    queryFn: () => api.listFolders?.() ?? Promise.resolve(emptyFolders),
    enabled: hasFolders,
  });
  const capability = useQuery({
    queryKey: ['methods', 'capabilities', 'lambda35-peak'],
    queryFn: () => api.getCapabilities(),
    staleTime: Infinity,
  });
  const model = capability.data?.targetModel || '—';
  const folders = folderQuery.data ?? emptyFolders;
  const ready = !hasFolders || folderQuery.isSuccess;
  const folderId = folders.some((folder) => folder.folderId === activeFolder) ? activeFolder : null;
  const breadcrumb = folderChain(folders, folderId);
  const rows = (listQuery.data ?? [])
    .filter((row) => (global || (row.folderId ?? null) === folderId) &&
      (!type || row.methodType === type) && (!status || draftStatus(row) === status) &&
      (!onlyFavorites || favorites.includes(row.methodId)))
    .sort((a, b) => {
      const compare = {
        name: () => a.name.localeCompare(b.name, 'zh-CN'),
        type: () => methodTypeLabel(a.methodType).localeCompare(methodTypeLabel(b.methodType), 'zh-CN'),
        status: () => draftStatus(a).localeCompare(draftStatus(b), 'zh-CN'),
        version: () => (a.latestPublishedRevisionNumber ?? 0) - (b.latestPublishedRevisionNumber ?? 0) || a.draftVersion - b.draftVersion,
        modified: () => Date.parse(a.updatedAtUtc) - Date.parse(b.updatedAtUtc),
      }[sort.field]();
      return (sort.direction === 'asc' ? 1 : -1) * compare || a.name.localeCompare(b.name, 'zh-CN');
    });
  const childFolders = (id: FolderId) => folders.filter((folder) => (folder.parentFolderId ?? null) === id)
    .sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'));
  const children = global ? [] : childFolders(folderId);
  const detail = rows.find((row) => row.methodId === detailId);
  const detailFolder = children.find((folder) => folder.folderId === detailFolderId);
  const wantsName = operation?.kind === 'createFolder' || operation?.kind === 'renameFolder';
  const wantsDestination = operation?.kind !== 'renameFolder';
  const filtered = Boolean(query || type || status || onlyFavorites);
  function clearFilters() { setSearch(''); setType(''); setStatus(''); setOnlyFavorites(false); }
  function selectMethod(id: string) { setDetailId(id); setDetailFolderId(undefined); }
  function selectFolder(id: string) { setDetailFolderId(id); setDetailId(undefined); }
  function toggleFavorite(id: string) {
    const next = favorites.includes(id) ? favorites.filter((favorite) => favorite !== id) : [...favorites, id];
    setFavorites(next);
    writeFavoriteMethods(next);
  }

  function disabledReason(id: FolderId) {
    if (operation?.kind === 'moveMethod' && id === (operation.method.folderId ?? null)) return '已在此文件夹';
    if (operation?.kind === 'moveFolder') {
      const source = operation.folder;
      if (id === (source.parentFolderId ?? null)) return '已在此文件夹下';
      if (folderChain(folders, id).some((folder) => folder.folderId === source.folderId)) return '不能移入自身或子文件夹';
    }
    return undefined;
  }

  function begin(op?: Operation) {
    setDestinationFilter('');
    setShowPath(false);
    setActionError('');
    setFolderName(op?.kind === 'renameFolder' ? op.folder.name : '');
    setDestination(!op || op.kind === 'createFolder' ? folderId : undefined);
    if (op) setOperation(op);
    else setNewOpen(true);
  }

  async function submitOperation() {
    if (!operation || working || (wantsName && !folderName.trim()) ||
      (wantsDestination && (destination === undefined || disabledReason(destination)))) return;
    setWorking(true);
    setActionError('');
    try {
      const parent = destination ?? null;
      if (operation.kind === 'createFolder' && api.createFolder) await api.createFolder(folderName.trim(), parent);
      else if (operation.kind === 'renameFolder' && api.renameFolder) await api.renameFolder(operation.folder.folderId, folderName.trim());
      else if (operation.kind === 'moveFolder' && api.moveFolder) await api.moveFolder(operation.folder.folderId, parent);
      else if (operation.kind === 'moveMethod' && api.moveMethod) await api.moveMethod(operation.method.methodId, parent);
      else { setActionError('当前服务不支持此操作。'); return; }
      if (wantsDestination) rememberFolder(parent);
      setOperation(undefined);
      await Promise.all([
        client.invalidateQueries({ queryKey: foldersListKey }),
        client.invalidateQueries({ queryKey: methodsListKey }),
      ]);
    } catch (error) {
      setActionError(error instanceof ApiError ? error.message : '操作失败，请检查服务器连接后重试。');
    } finally {
      setWorking(false);
    }
  }

  function openFolder(id: FolderId, keepDetails = false) {
    if (!keepDetails && (global || id !== folderId)) { setDetailId(undefined); setDetailFolderId(undefined); }
    setGlobal(false);
    setActiveFolder(id);
    const ancestors = folderChain(folders, id).slice(0, -1).map((folder) => folder.folderId);
    setExpanded((old) => [...new Set([...old, rootTreeId, ...ancestors])]);
  }

  const treeItems = (id: FolderId, seen = new Set<string>()): React.ReactNode => (
    childFolders(id).filter((item) => !seen.has(item.folderId)).map((item) => (
      <TreeItem key={item.folderId} itemId={item.folderId} label={item.name}
        sx={{ '& .MuiTreeItem-label': { overflowWrap: 'anywhere', whiteSpace: 'normal' } }}>
        {treeItems(item.folderId, new Set([...seen, item.folderId]))}
      </TreeItem>
    ))
  );
  const picker = () => renderFolderPicker({
    folders, destination, current: folderId, filter: destinationFilter,
    setFilter: (value) => { setDestinationFilter(value); setShowPath(false); }, select: setDestination, disabledReason, showPath,
  });
  const open = (row: WavelengthScanMethodSummary) => onOpenMethod({ methodId: row.methodId, name: row.name });
  const folderButton = (folder: MethodFolder) => (
    <Button startIcon={<FolderOutlinedIcon fontSize="small" />} onClick={(event) => { event.stopPropagation(); openFolder(folder.folderId); }}
      aria-label={`打开文件夹 ${folder.name}`} sx={entryNameStyle}>{folder.name}</Button>
  );
  const methodName = (row: WavelengthScanMethodSummary) => (
    <Button startIcon={<DescriptionOutlinedIcon fontSize="small" />} aria-label={`打开 ${row.name}`}
      onClick={(event) => { event.stopPropagation(); selectMethod(row.methodId); open(row); }} sx={entryNameStyle}>{row.name}</Button>
  );
  const methodMeta = (row: WavelengthScanMethodSummary) => (
    <Stack direction="row" sx={{ flexWrap: 'wrap', columnGap: 0.75, overflowWrap: 'anywhere', color: 'text.secondary' }}>
      <Typography variant="caption">{row.methodCode}</Typography>
      {global && <Typography variant="caption">{folderPath(folders, row.folderId ?? null)}</Typography>}
    </Stack>
  );
  const badge = (row: WavelengthScanMethodSummary) => (
    <Chip size="small" variant="outlined" label={draftStatus(row)} sx={{ height: 22 }}
      color={draftStatus(row) === '已发布' ? 'success' : row.latestPublishedRevisionNumber == null ? 'default' : 'warning'} />
  );
  const modified = (row: WavelengthScanMethodSummary) => {
    const date = new Date(row.updatedAtUtc);
    return (
      <Stack sx={{ overflowWrap: 'anywhere' }}>
        <Typography variant="body2">{Number.isNaN(date.getTime()) ? '—' : methodDate.format(date)}</Typography>
        <Typography variant="caption" color="text.secondary">{row.updatedBy || '未记录'}</Typography>
      </Stack>
    );
  };
  const rowSelect = (label: string, select: () => void) => ({
    tabIndex: 0, 'aria-label': label,
    onClick: select,
    onKeyDown: (event: React.KeyboardEvent) => {
      if (event.currentTarget === event.target && ['Enter', ' '].includes(event.key)) {
        event.preventDefault();
        select();
      }
    },
  });
  const rowActions = (method?: WavelengthScanMethodSummary, folder?: MethodFolder) => {
    const label = method?.name ?? folder?.name;
    const starred = method != null && favorites.includes(method.methodId);
    return (
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'flex-end' }}>
        {method && <IconButton size="small" aria-label={`${starred ? '取消收藏' : '收藏'} ${label}`} aria-pressed={starred}
          color={starred ? 'warning' : 'default'} onClick={(event) => { event.stopPropagation(); toggleFavorite(method.methodId); }}>
          {starred ? <StarOutlinedIcon fontSize="small" /> : <StarBorderOutlinedIcon fontSize="small" />}
        </IconButton>}
        <IconButton size="small" aria-haspopup="menu" aria-label={`${label}的更多操作`}
          onClick={(event) => { event.stopPropagation(); setMenu({ anchor: event.currentTarget, method, folder }); }}>
          <MoreHorizOutlinedIcon fontSize="small" />
        </IconButton>
      </Stack>
    );
  };
  const sortHeader = (field: SortKey, wideOnly = false) => (
    <TableCell className={wideOnly ? 'method-library-wide' : field === 'modified' ? 'method-library-modified' : undefined} sortDirection={sort.field === field ? sort.direction : false}>
      <TableSortLabel active={sort.field === field} direction={sort.field === field ? sort.direction : 'asc'}
        onClick={() => setSort({ field, direction: sort.field === field && sort.direction === 'asc' ? 'desc' : 'asc' })}>
        {sortLabels[field]}
      </TableSortLabel>
    </TableCell>
  );
  const menuMethod = menu?.method;
  const menuFolder = menu?.folder;
  const toolbarRow = { gap: 'var(--wb-space-sm)', flexWrap: 'wrap', alignItems: 'center' } as const;
  const panelHeader = { minHeight: 'var(--wb-panel-header)', px: 'var(--wb-inset)', gap: 0.5, alignItems: 'center',
    bgcolor: 'var(--wb-subtle)', borderBottom: '1px solid var(--wb-rule)' } as const;

  return (
    <Box className="wb-workspace" sx={{ height: '100%', overflow: 'hidden', bgcolor: 'background.paper' }}>
      <Group orientation="horizontal" style={{ height: '100%' }}>
        {hasFolders && foldersOpen && <>
          <Panel id="method-folders" defaultSize="220px" minSize="150px" maxSize="35%">
            <Stack sx={{ height: '100%', minWidth: 0, bgcolor: 'var(--wb-subtle)' }}>
              <Stack direction="row" sx={panelHeader}>
                <Typography variant="subtitle2" sx={{ flex: 1 }}>目录</Typography>
                {api.createFolder && <IconButton size="small" aria-label="在目录中新建文件夹" title="新建文件夹" disabled={!ready}
                  onClick={() => begin({ kind: 'createFolder' })}><AddOutlinedIcon fontSize="small" /></IconButton>}
                <IconButton size="small" aria-label="隐藏目录" title="隐藏目录" onClick={() => setFoldersOpen(false)}>
                  <ChevronLeftOutlinedIcon fontSize="small" />
                </IconButton>
              </Stack>
              <Box sx={{ overflow: 'auto', flex: 1, p: 'var(--wb-space-sm)' }}>
                {folderQuery.isPending && <Typography role="status">正在加载目录…</Typography>}
                {folderQuery.isSuccess && <SimpleTreeView selectedItems={folderId ?? rootTreeId} expandedItems={expanded}
                  onExpandedItemsChange={(_, ids) => setExpanded(ids)}
                  onSelectedItemsChange={(_, id) => { if (id) openFolder(id === rootTreeId ? null : id); }}
                  expansionTrigger="iconContainer" aria-label="方法库目录树"
                  slots={{ endIcon: FolderOutlinedIcon }}>
                  <TreeItem itemId={rootTreeId} label="方法库">{treeItems(null)}</TreeItem>
                </SimpleTreeView>}
              </Box>
            </Stack>
          </Panel>
          <Separator className="wb-splitter" aria-label="调整目录和方法列表宽度" />
        </>}
        <Panel id="method-main" minSize="500px">
          <Stack sx={{ height: '100%', minWidth: 0, overflow: 'hidden' }}>
            <Stack component="header" spacing={1} sx={{ px: 'var(--wb-workspace-inset)', py: 'var(--wb-inset)', borderBottom: '1px solid var(--wb-rule)' }}>
              <Stack direction="row" sx={toolbarRow}>
                {hasFolders && !foldersOpen && <Button variant="outlined" size="small" onClick={() => setFoldersOpen(true)}>显示目录</Button>}
                <Typography component="h1" variant="h6" sx={{ flex: 1 }}>方法库</Typography>
                {api.createFolder && <Button variant="outlined" size="small" disabled={!ready} onClick={() => begin({ kind: 'createFolder' })}>新建文件夹</Button>}
                <Button variant="contained" size="small" disabled={!ready} onClick={() => begin()}>新建方法</Button>
              </Stack>
              <Stack direction="row" sx={toolbarRow}>
                <TextField slotProps={{ htmlInput: { 'aria-label': '搜索方法' } }}
                  placeholder="搜索方法" size="small" value={search} onChange={(event) => setSearch(event.target.value)} sx={{ width: 290 }} />
                {hasFolders && <TextField select size="small" value={global ? 'all' : 'folder'} sx={{ minWidth: 115 }}
                  slotProps={{ select: { 'aria-label': '搜索范围' } }}
                  onChange={(event) => { setGlobal(event.target.value === 'all'); setDetailId(undefined); setDetailFolderId(undefined); }}>
                  <MenuItem value="folder">当前目录</MenuItem><MenuItem value="all">全部方法</MenuItem>
                </TextField>}
                <Box sx={{ flex: 1 }} />
                <ToggleButtonGroup exclusive size="small" value={view} aria-label="列表视图"
                  onChange={(_, next: 'table' | 'cards' | null) => { if (next) setView(next); }}>
                  <ToggleButton value="table" sx={{ gap: 0.5 }}><ViewListOutlinedIcon fontSize="small" />表格</ToggleButton>
                  <ToggleButton value="cards" sx={{ gap: 0.5 }}><GridViewOutlinedIcon fontSize="small" />卡片</ToggleButton>
                </ToggleButtonGroup>
                <ToggleButton value="details" size="small" selected={detailsOpen} onChange={() => setDetailsOpen(!detailsOpen)} sx={{ gap: 0.5 }}>
                  <VerticalSplitOutlinedIcon fontSize="small" />详情
                </ToggleButton>
              </Stack>
              {hasFolders && <Stack direction="row" component="nav" sx={{ ...toolbarRow, gap: 0.35 }} aria-label="当前目录路径">
                <Button size="small" onClick={() => openFolder(null)} sx={{ minWidth: 0 }}>方法库</Button>
                {breadcrumb.map((part) => <Button key={part.folderId} size="small" onClick={() => openFolder(part.folderId)}
                  sx={{ overflowWrap: 'anywhere', minWidth: 0 }}>/ {part.name}</Button>)}
                {global && <Typography variant="caption" color="text.secondary">搜索全部方法，当前目录不变</Typography>}
              </Stack>}
              <Stack direction="row" sx={toolbarRow}>
                <TextField select size="small" value={type} sx={{ minWidth: 110 }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': '方法类型' } }} onChange={(event) => setType(event.target.value)}>
                  <MenuItem value="">所有类型</MenuItem>
                  {Object.entries(methodTypeLabels).map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                </TextField>
                <TextField select size="small" value={status} sx={{ minWidth: 110 }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': '草稿状态' } }} onChange={(event) => setStatus(event.target.value)}>
                  <MenuItem value="">所有状态</MenuItem>
                  {['未发布', '已发布', '草稿已修改'].map((value) => <MenuItem key={value} value={value}>{value}</MenuItem>)}
                </TextField>
                <ToggleButton value="favorites" aria-label="仅显示收藏" size="small" selected={onlyFavorites}
                  onChange={() => setOnlyFavorites(!onlyFavorites)} sx={{ gap: 0.5 }}><StarBorderOutlinedIcon fontSize="small" />收藏</ToggleButton>
                <Button size="small" disabled={!filtered} onClick={clearFilters}>清除筛选</Button>
                <Box sx={{ flex: 1 }} />
                <Button size="small" disabled={listQuery.isFetching || (hasFolders && folderQuery.isFetching)}
                  onClick={() => { void listQuery.refetch(); if (hasFolders) void folderQuery.refetch(); }}>刷新</Button>
                <TextField select size="small" value={sort.field + ':' + sort.direction} sx={{ minWidth: 108 }}
                  slotProps={{ select: { 'aria-label': '排序方式' } }}
                  onChange={(event) => { const [field, direction] = event.target.value.split(':') as [SortKey, 'asc' | 'desc']; setSort({ field, direction }); }}>
                  {Object.entries(sortLabels).flatMap(([field, label]) => (['asc', 'desc'] as const).map((direction) =>
                    <MenuItem key={field + direction} value={field + ':' + direction}>{label} {direction === 'asc' ? '↑' : '↓'}</MenuItem>
                  ))}
                </TextField>
              </Stack>
            </Stack>
            <Box sx={{ flex: 1, minWidth: 0, minHeight: 0 }}>
              <Group orientation="horizontal" style={{ height: '100%' }}>
                <Panel id="method-list" minSize="320px">
                  <Box role="region" aria-label="方法列表" sx={{ height: '100%', minWidth: 0, overflow: 'auto',
                    containerType: 'inline-size', containerName: 'method-results' }}>
                    {folderQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void folderQuery.refetch()}>重试目录</Button>}>加载目录失败。</Alert>}
                    {listQuery.isPending && <Box sx={{ p: 'var(--wb-inset)' }} role="status">正在加载方法库…</Box>}
                    {listQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void listQuery.refetch()}>重试</Button>}>
                      加载方法库失败：{listQuery.error instanceof ApiError ? listQuery.error.message : '无法连接 Server。'}
                    </Alert>}
                    {listQuery.isSuccess && rows.length === 0 && (filtered || children.length === 0) && <Alert severity="info"
                      action={filtered && <Button size="small" onClick={clearFilters}>清除搜索</Button>}>
                      {filtered ? '未找到匹配的方法。' : '暂无方法。点击“新建方法”创建草稿。'}
                    </Alert>}
                    {view === 'table' ? (rows.length > 0 || children.length > 0) && (
                      <Table stickyHeader size="small" aria-label="方法库列表" sx={[tableStyle, dense && { '& .MuiTableCell-root': { py: 0.25 } }]}>
                        <TableHead><TableRow>
                          {sortHeader('name')}{sortHeader('type', true)}
                          <TableCell className="method-library-wide">仪器</TableCell>
                          {sortHeader('status', true)}{sortHeader('version', true)}{sortHeader('modified')}
                          <TableCell sx={{ width: 76 }} aria-label="操作" />
                        </TableRow></TableHead>
                        <TableBody>
                          {children.map((folder) => <TableRow key={folder.folderId} hover selected={detailFolderId === folder.folderId}
                            {...rowSelect(folder.name, () => selectFolder(folder.folderId))}>
                            <TableCell>{folderButton(folder)}</TableCell><TableCell className="method-library-wide">文件夹</TableCell>
                            <TableCell className="method-library-wide">—</TableCell><TableCell className="method-library-wide">—</TableCell>
                            <TableCell className="method-library-wide">—</TableCell><TableCell className="method-library-modified">—</TableCell><TableCell>{rowActions(undefined, folder)}</TableCell>
                          </TableRow>)}
                          {rows.map((row) => <TableRow key={row.methodId} hover selected={detailId === row.methodId}
                            {...rowSelect(row.name, () => selectMethod(row.methodId))}>
                            <TableCell>
                              {methodName(row)}
                              {methodMeta(row)}
                              <Stack className="method-library-compact" direction="row" sx={{ gap: 0.5, flexWrap: 'wrap', alignItems: 'center' }}>
                                <Typography variant="caption" color="text.secondary">{methodTypeLabel(row.methodType)} · {model}</Typography>
                                {badge(row)}<Typography variant="caption">{version(row)}</Typography>
                              </Stack>
                            </TableCell>
                            <TableCell className="method-library-wide">{methodTypeLabel(row.methodType)}</TableCell>
                            <TableCell className="method-library-wide">{model}</TableCell><TableCell className="method-library-wide">{badge(row)}</TableCell>
                            <TableCell className="method-library-wide">{version(row)}</TableCell><TableCell className="method-library-modified">{modified(row)}</TableCell><TableCell>{rowActions(row)}</TableCell>
                          </TableRow>)}
                        </TableBody>
                      </Table>
                    ) : (
                      <Box aria-label="方法库卡片" sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 235px), 1fr))',
                        gap: 1, alignItems: 'start', p: 'var(--wb-inset)' }}>
                        {children.map((folder) => <Card key={folder.folderId} variant="outlined" sx={{ ...cardStyle, bgcolor: detailFolderId === folder.folderId ? 'action.selected' : undefined }}
                          {...rowSelect(folder.name, () => selectFolder(folder.folderId))}>
                          {folderButton(folder)}
                          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                            <Typography variant="caption" color="text.secondary">{childFolders(folder.folderId).length} 个子文件夹</Typography>{rowActions(undefined, folder)}
                          </Stack>
                        </Card>)}
                        {rows.map((row) => <Card key={row.methodId} variant="outlined" sx={{ ...cardStyle, bgcolor: detailId === row.methodId ? 'action.selected' : undefined }}
                          {...rowSelect(row.name, () => selectMethod(row.methodId))}>
                          {methodName(row)}
                          <Stack direction="row" sx={{ ...toolbarRow, gap: 0.5 }}>
                            <Typography variant="caption">{methodTypeLabel(row.methodType)} · {model}</Typography>
                            {badge(row)}<Typography variant="caption">{version(row)}</Typography>
                          </Stack>
                          {methodMeta(row)}
                          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>{modified(row)}{rowActions(row)}</Stack>
                        </Card>)}
                      </Box>
                    )}
                  </Box>
                </Panel>
                {detailsOpen && <>
                  <Separator className="wb-splitter" aria-label="调整方法列表和详情宽度" />
                  <Panel id="method-details" defaultSize="295px" minSize="200px" maxSize="55%">
                    <Stack component="aside" aria-label="方法详情" sx={{ height: '100%', minWidth: 0, borderLeft: '1px solid var(--wb-rule)' }}>
                      <Stack direction="row" sx={panelHeader}>
                        <Typography variant="subtitle2" sx={{ flex: 1 }}>详情</Typography>
                        <IconButton size="small" aria-label="关闭详情" title="关闭详情" onClick={() => setDetailsOpen(false)}>
                          <CloseOutlinedIcon fontSize="small" />
                        </IconButton>
                      </Stack>
                      <Stack spacing={1.25} sx={{ p: 'var(--wb-inset)', overflow: 'auto', overflowWrap: 'anywhere' }}>
                        {!detail && !detailFolder && <Typography variant="body2" color="text.secondary">选择一个方法或文件夹查看详情。</Typography>}
                        {detail && <>
                          <Typography variant="subtitle1" component="h2">{detail.name}</Typography>
                          <Typography variant="caption" color="text.secondary">{detail.methodCode} · {methodTypeLabel(detail.methodType)}</Typography>
                          {detail.description && <Typography variant="body2">{detail.description}</Typography>}
                          <Stack direction="row" sx={toolbarRow}>{badge(detail)}<Typography variant="caption">{version(detail)}</Typography></Stack>
                          <Typography variant="body2">仪器：{model}</Typography>
                          <Typography variant="body2">目录：{folderPath(folders, detail.folderId ?? null)}</Typography>
                          {modified(detail)}
                          <Stack direction="row" sx={toolbarRow}>
                            <Button size="small" variant="contained" onClick={() => open(detail)}>打开方法</Button>
                            {hasFolders && (detail.folderId == null || folders.some((folder) => folder.folderId === detail.folderId)) &&
                              (global || folderId !== (detail.folderId ?? null)) &&
                              <Button size="small" onClick={() => openFolder(detail.folderId ?? null, true)}>转到目录</Button>}
                            {api.moveMethod && ready && <Button size="small" onClick={() => begin({ kind: 'moveMethod', method: detail })}>移动</Button>}
                          </Stack>
                        </>}
                        {detailFolder && <>
                          <Typography variant="subtitle1" component="h2">{detailFolder.name}</Typography>
                          <Typography variant="body2">目录：{folderPath(folders, detailFolder.folderId)}</Typography>
                          <Typography variant="body2">{childFolders(detailFolder.folderId).length} 个子文件夹</Typography>
                          <Stack direction="row" sx={toolbarRow}>
                            <Button size="small" variant="contained" onClick={() => openFolder(detailFolder.folderId)}>打开文件夹</Button>
                            {api.renameFolder && <Button size="small" onClick={() => begin({ kind: 'renameFolder', folder: detailFolder })}>重命名</Button>}
                            {api.moveFolder && <Button size="small" onClick={() => begin({ kind: 'moveFolder', folder: detailFolder })}>移动</Button>}
                          </Stack>
                        </>}
                      </Stack>
                    </Stack>
                  </Panel>
                </>}
              </Group>
            </Box>
            <Typography component="footer" variant="caption" sx={{ px: 'var(--wb-inset)', py: 0.25,
              textAlign: 'right', color: 'text.secondary', bgcolor: 'var(--wb-subtle)', borderTop: '1px solid var(--wb-rule)' }}>
              {children.length} 个文件夹 · {rows.length} 个方法 · {global ? '全部方法' : '当前目录'}
            </Typography>
          </Stack>
        </Panel>
      </Group>
      <Menu anchorEl={menu?.anchor} open={Boolean(menu)} onClose={() => setMenu(undefined)}>
        {menuMethod && <MenuItem onClick={() => { setMenu(undefined); selectMethod(menuMethod.methodId); open(menuMethod); }}>打开方法</MenuItem>}
        {menuMethod && global && (menuMethod.folderId == null || folders.some((item) => item.folderId === menuMethod.folderId)) &&
          <MenuItem onClick={() => { selectMethod(menuMethod.methodId); openFolder(menuMethod.folderId ?? null, true); setMenu(undefined); }}>转到目录</MenuItem>}
        {menuMethod && api.moveMethod && ready &&
          <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'moveMethod', method: menuMethod }); }}>移动</MenuItem>}
        {menuFolder && <MenuItem onClick={() => { setMenu(undefined); openFolder(menuFolder.folderId); }}>打开文件夹</MenuItem>}
        {menuFolder && api.renameFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'renameFolder', folder: menuFolder }); }}>重命名</MenuItem>}
        {menuFolder && api.moveFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'moveFolder', folder: menuFolder }); }}>移动</MenuItem>}
      </Menu>
      {newOpen && <NewMethodDialog onClose={() => setNewOpen(false)}
        folderPicker={hasFolders ? picker() : undefined}
        destinationSummary={hasFolders ? renderFolderDestination(folders, destination, '保存到', showPath, () => setShowPath(!showPath)) : undefined}
        destinationReady={!hasFolders || destination !== undefined}
        onCreate={(draft) => {
          setNewOpen(false);
          onNewMethod(hasFolders ? { ...draft, folderId: destination ?? null } : draft);
        }} />}
      {operation && <Dialog open fullWidth maxWidth={wantsDestination ? 'sm' : 'xs'} aria-labelledby="method-library-operation-title"
        onClose={() => { if (!working) setOperation(undefined); }}
        onSubmit={(event) => { event.preventDefault(); void submitOperation(); }}
        slotProps={{ paper: { component: 'form', sx: { height: wantsDestination ? 'min(540px, calc(100dvh - 48px))' : undefined } } }}>
        <DialogTitle id="method-library-operation-title">{titles[operation.kind]}</DialogTitle>
        <DialogContent dividers sx={{ display: 'flex', flexDirection: 'column', gap: 1, overflow: wantsDestination ? 'hidden' : 'auto' }}>
          {operation.kind === 'moveMethod' && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{operation.method.name}</Typography>}
          {operation.kind === 'moveFolder' && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{operation.folder.name}</Typography>}
          {wantsName && <TextField required label="文件夹名称" value={folderName} autoFocus onChange={(event) => setFolderName(event.target.value)}
            slotProps={{ htmlInput: { maxLength: 200 } }} />}
          {actionError && <Alert severity="error">{actionError}</Alert>}
          {wantsDestination && picker()}
        </DialogContent>
        <DialogActions>
          {wantsDestination && renderFolderDestination(folders, destination, operation.kind === 'createFolder' ? '保存到' : '移动到', showPath, () => setShowPath(!showPath))}
          <Button disabled={working} onClick={() => setOperation(undefined)}>取消</Button>
          <Button type="submit" variant="contained" disabled={working || (wantsName && !folderName.trim()) || (wantsDestination && destination === undefined)}>
            {operation.kind === 'createFolder' ? '创建' : operation.kind === 'renameFolder' ? '保存' : '移动'}
          </Button>
        </DialogActions>
      </Dialog>}
    </Box>
  );
}
