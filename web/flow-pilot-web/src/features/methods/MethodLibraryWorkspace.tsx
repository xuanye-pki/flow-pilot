import { useState } from 'react';
import {
  Alert, Box, Button, Card, Chip, Dialog, DialogActions, DialogContent, DialogTitle, MenuItem, Stack,
  Table, TableBody, TableCell, TableContainer, TableHead, TableRow, TableSortLabel, TextField,
  ToggleButton, ToggleButtonGroup, Typography,
} from '@mui/material';
import AddOutlinedIcon from '@mui/icons-material/AddOutlined';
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
import { rememberFolder, type FolderId } from './methodFolderPreferences';

export const methodsListKey = ['methods', 'list'] as const;
const foldersListKey = ['methods', 'folders'] as const;
const emptyFolders: MethodFolder[] = [];
const rootTreeId = 'method-folder-root';
const methodDate = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'short' });
const panelContent = { height: '100%', minWidth: 0, overflow: 'auto', p: 'var(--wb-workspace-inset)' };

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
  const [sort, setSort] = useState<'asc' | 'desc'>('desc');
  const [activeFolder, setActiveFolder] = useState<FolderId>(null);
  const [expanded, setExpanded] = useState([rootTreeId]);
  const [foldersOpen, setFoldersOpen] = useState(true);
  const [detailId, setDetailId] = useState<string>();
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
  const folders = folderQuery.data ?? emptyFolders;
  const ready = !hasFolders || folderQuery.isSuccess;
  const folderId = folders.some((folder) => folder.folderId === activeFolder) ? activeFolder : null;
  const breadcrumb = folderChain(folders, folderId);
  const rows = (listQuery.data ?? [])
    .filter((row) => (global || (row.folderId ?? null) === folderId) &&
      (!type || row.methodType === type) && (!status || draftStatus(row) === status))
    .sort((a, b) => (sort === 'asc' ? 1 : -1) * (Date.parse(a.updatedAtUtc) - Date.parse(b.updatedAtUtc)) ||
      a.name.localeCompare(b.name, 'zh-CN'));
  const childFolders = (id: FolderId) => folders.filter((folder) => (folder.parentFolderId ?? null) === id)
    .sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'));
  const children = global ? [] : childFolders(folderId);
  const detail = rows.find((row) => row.methodId === detailId);
  const wantsName = operation?.kind === 'createFolder' || operation?.kind === 'renameFolder';
  const wantsDestination = operation?.kind !== 'renameFolder';
  const filtered = Boolean(query || type || status);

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
    setDestination((!op || op.kind === 'createFolder') && !global ? folderId : undefined);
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
    if (!keepDetails && (global || id !== folderId)) setDetailId(undefined);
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
    folders, destination, current: global ? undefined : folderId, filter: destinationFilter,
    setFilter: (value) => { setDestinationFilter(value); setShowPath(false); }, select: setDestination, disabledReason, showPath,
  });
  const open = (row: WavelengthScanMethodSummary) => onOpenMethod({ methodId: row.methodId, name: row.name });
  const folderActions = (folder: MethodFolder) => (
    <Stack direction="row" sx={{ gap: 0.5, flexWrap: 'wrap' }}>
      {api.renameFolder && <Button size="small" aria-label={`重命名文件夹 ${folder.name}`} onClick={() => begin({ kind: 'renameFolder', folder })}>重命名</Button>}
      {api.moveFolder && <Button size="small" aria-label={`移动文件夹 ${folder.name}`} onClick={() => begin({ kind: 'moveFolder', folder })}>移动</Button>}
    </Stack>
  );
  const folderButton = (folder: MethodFolder) => (
    <Button startIcon={<FolderOutlinedIcon />} onClick={() => openFolder(folder.folderId)}
      aria-label={`打开文件夹 ${folder.name}`} sx={{ textAlign: 'left', overflowWrap: 'anywhere', minWidth: 0 }}>{folder.name}</Button>
  );
  const actions = (row: WavelengthScanMethodSummary) => (
    <Stack direction="row" sx={{ gap: 0.5, flexWrap: 'wrap' }}>
      <Button size="small" aria-label={`打开 ${row.name}`} onClick={() => open(row)}>打开</Button>
      <Button size="small" aria-label={`查看详情 ${row.name}`} onClick={() => setDetailId(row.methodId)}>详情</Button>
    </Stack>
  );
  const name = (row: WavelengthScanMethodSummary, full = false) => (
    <Stack spacing={0.25} sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
      <Typography variant="body1" sx={{ fontWeight: 600 }}>{row.name}</Typography>
      <Typography variant="caption" color="text.secondary">{row.methodCode}{full && row.description ? ` · ${row.description}` : ''}</Typography>
      {global && !full && <Typography variant="caption" color="text.secondary">{folderPath(folders, row.folderId ?? null)}</Typography>}
    </Stack>
  );
  const info = (row: WavelengthScanMethodSummary) => (
    <Stack direction="row" sx={{ gap: 0.6, flexWrap: 'wrap', alignItems: 'center' }}>
      <Typography variant="caption" color="text.secondary">{methodTypeLabel(row.methodType)}</Typography>
      <Chip size="small" variant="outlined" label={draftStatus(row)}
        color={draftStatus(row) === '已发布' ? 'success' : row.latestPublishedRevisionNumber == null ? 'default' : 'warning'} />
      {row.latestPublishedRevisionNumber != null && <Typography variant="caption">V{row.latestPublishedRevisionNumber}</Typography>}
    </Stack>
  );
  const modified = (row: WavelengthScanMethodSummary) => {
    const date = new Date(row.updatedAtUtc);
    return (
      <Stack spacing={0.2}>
        <Typography variant="body2">{Number.isNaN(date.getTime()) ? '—' : methodDate.format(date)}</Typography>
        <Typography variant="caption" color="text.secondary">{row.updatedBy || '未记录'}</Typography>
      </Stack>
    );
  };

  return (
    <Box className="wb-workspace" sx={{ height: '100%', overflow: 'hidden' }}>
      <header className="wb-workspace-heading">
        <h1>方法库</h1>
        <div className="wb-command-bar">
          {hasFolders && <Button variant="outlined" aria-pressed={foldersOpen} onClick={() => setFoldersOpen(!foldersOpen)}>
            {foldersOpen ? '隐藏目录' : '显示目录'}
          </Button>}
          {api.createFolder && <Button variant="outlined" disabled={!ready} onClick={() => begin({ kind: 'createFolder' })}>新建文件夹</Button>}
          <Button variant="contained" startIcon={<AddOutlinedIcon />} disabled={!ready} onClick={() => begin()}>新建方法</Button>
          <Button variant="outlined" disabled={listQuery.isFetching || (hasFolders && folderQuery.isFetching)}
            onClick={() => { void listQuery.refetch(); if (hasFolders) void folderQuery.refetch(); }}>刷新</Button>
        </div>
      </header>
      <Box sx={{ display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: 'var(--wb-space-sm)', px: 'var(--wb-inset)', py: 'var(--wb-space-sm)', bgcolor: 'background.paper', borderBottom: '1px solid var(--wb-rule)' }}>
        <TextField label="搜索方法" placeholder="按名称或标识搜索" size="small" value={search} onChange={(event) => setSearch(event.target.value)}
          sx={{ width: 270, maxWidth: '100%' }} />
        {hasFolders && <TextField label="搜索范围" select size="small" value={global ? 'all' : 'folder'} sx={{ minWidth: 115 }}
          onChange={(event) => { setGlobal(event.target.value === 'all'); setDetailId(undefined); }}>
          <MenuItem value="folder">当前目录</MenuItem><MenuItem value="all">全部方法</MenuItem>
        </TextField>}
        <TextField label="方法类型" select size="small" value={type} onChange={(event) => setType(event.target.value)} sx={{ minWidth: 120 }}>
          <MenuItem value="">所有类型</MenuItem>
          {Object.entries(methodTypeLabels).map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
        </TextField>
        <TextField label="草稿状态" select size="small" value={status} onChange={(event) => setStatus(event.target.value)} sx={{ minWidth: 120 }}>
          <MenuItem value="">所有状态</MenuItem>
          {['未发布', '已发布', '草稿已修改'].map((value) => <MenuItem key={value} value={value}>{value}</MenuItem>)}
        </TextField>
        <Box sx={{ flex: 1 }} />
        <Typography variant="body2" color="text.secondary">{listQuery.isSuccess ? `共 ${rows.length} 个方法` : ''}</Typography>
        <ToggleButtonGroup exclusive size="small" value={view} aria-label="列表视图"
          onChange={(_, next: 'table' | 'cards' | null) => { if (next) setView(next); }}>
          <ToggleButton value="table">表格</ToggleButton><ToggleButton value="cards">卡片</ToggleButton>
        </ToggleButtonGroup>
      </Box>
      <Box sx={{ flex: 1, minHeight: 0, minWidth: 0 }}>
        <Group orientation="horizontal" style={{ height: '100%' }}>
          {hasFolders && foldersOpen && <>
            <Panel id="method-folders" defaultSize="220px" minSize="150px">
              <Stack spacing={0.75} sx={{ ...panelContent, bgcolor: 'background.paper' }}>
                <Typography variant="subtitle2">目录</Typography>
                {folderQuery.isPending && <Typography role="status">正在加载目录…</Typography>}
                {folderQuery.isSuccess && <SimpleTreeView selectedItems={folderId ?? rootTreeId} expandedItems={expanded}
                  onExpandedItemsChange={(_, ids) => setExpanded(ids)}
                  onSelectedItemsChange={(_, id) => { if (id) openFolder(id === rootTreeId ? null : id); }}
                  expansionTrigger="iconContainer" aria-label="方法库目录树">
                  <TreeItem itemId={rootTreeId} label="方法库">{treeItems(null)}</TreeItem>
                </SimpleTreeView>}
              </Stack>
            </Panel>
            <Separator className="wb-splitter" aria-label="调整目录和方法列表宽度" />
          </>}
          <Panel id="method-list" minSize="320px">
            <Stack spacing={1.25} sx={panelContent}>
              {hasFolders && <Stack direction="row" sx={{ alignItems: 'center', gap: 0.3, flexWrap: 'wrap' }} aria-label="当前目录路径">
                <Button size="small" onClick={() => openFolder(null)}>方法库</Button>
                {breadcrumb.map((part) => <Button key={part.folderId} size="small" onClick={() => openFolder(part.folderId)}
                  sx={{ overflowWrap: 'anywhere', minWidth: 0 }}>/ {part.name}</Button>)}
                {global && <Typography variant="caption" color="text.secondary">搜索全部方法</Typography>}
              </Stack>}
              {folderQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void folderQuery.refetch()}>重试目录</Button>}>加载目录失败。</Alert>}
              {listQuery.isPending && <Typography role="status">正在加载方法库…</Typography>}
              {listQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void listQuery.refetch()}>重试</Button>}>
                加载方法库失败：{listQuery.error instanceof ApiError ? listQuery.error.message : '无法连接 Server。'}
              </Alert>}
              {listQuery.isSuccess && rows.length === 0 && (filtered || children.length === 0) && <Alert severity="info"
                action={filtered && <Button size="small" onClick={() => { setSearch(''); setType(''); setStatus(''); }}>清除搜索</Button>}>
                {filtered ? '未找到匹配的方法。' : '暂无方法。点击“新建方法”创建草稿。'}
              </Alert>}
              {view === 'table' ? (rows.length > 0 || children.length > 0) && (
                <TableContainer sx={{ bgcolor: 'background.paper', border: '1px solid var(--wb-rule)' }}>
                  <Table size={dense ? 'small' : 'medium'} aria-label="方法库列表" sx={{ tableLayout: 'fixed', minWidth: 440 }}>
                    <TableHead><TableRow>
                      <TableCell>方法名称</TableCell>
                      <TableCell sortDirection={sort} sx={{ width: 135 }}><TableSortLabel active direction={sort}
                        onClick={() => setSort(sort === 'desc' ? 'asc' : 'desc')}>最后修改</TableSortLabel></TableCell>
                      <TableCell sx={{ width: 110 }}>操作</TableCell>
                    </TableRow></TableHead>
                    <TableBody>
                      {children.map((folder) => <TableRow key={folder.folderId} hover><TableCell colSpan={2}>{folderButton(folder)}</TableCell><TableCell>{folderActions(folder)}</TableCell></TableRow>)}
                      {rows.map((row) => <TableRow key={row.methodId} hover selected={detailId === row.methodId}>
                        <TableCell><Stack spacing={0.5}>{name(row)}{info(row)}</Stack></TableCell>
                        <TableCell>{modified(row)}</TableCell><TableCell>{actions(row)}</TableCell>
                      </TableRow>)}
                    </TableBody>
                  </Table>
                </TableContainer>
              ) : (
                <Box aria-label="方法库卡片" sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 232px), 1fr))', gap: 1, alignItems: 'start' }}>
                  {children.map((folder) => <Card key={folder.folderId} variant="outlined" sx={{ p: 1.25 }}>{folderButton(folder)}{folderActions(folder)}</Card>)}
                  {rows.map((row) => <Card key={row.methodId} variant="outlined" sx={{ p: 1.25, bgcolor: detailId === row.methodId ? 'action.selected' : undefined }}>
                    <Stack spacing={0.75}>{name(row)}{info(row)}{modified(row)}{actions(row)}</Stack>
                  </Card>)}
                </Box>
              )}
            </Stack>
          </Panel>
          {detail && <>
            <Separator className="wb-splitter" aria-label="调整方法列表和详情宽度" />
            <Panel id="method-details" defaultSize="295px" minSize="200px">
              <Stack spacing={1.25} aria-label="方法详情" sx={{ ...panelContent, bgcolor: 'background.paper' }}>
                <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
                  <Typography variant="subtitle2">方法详情</Typography>
                  <Button size="small" onClick={() => setDetailId(undefined)}>关闭详情</Button>
                </Stack>
                {name(detail, true)}{info(detail)}
                <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>目录：{folderPath(folders, detail.folderId ?? null)}</Typography>
                <Typography variant="body2">草稿修订：{detail.draftVersion}</Typography>
                {modified(detail)}
                <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.5 }}>
                  <Button size="small" variant="contained" onClick={() => open(detail)}>打开方法</Button>
                  {hasFolders && (detail.folderId == null || folders.some((folder) => folder.folderId === detail.folderId)) &&
                   (global || folderId !== (detail.folderId ?? null)) &&
                    <Button size="small" onClick={() => openFolder(detail.folderId ?? null, true)}>转到目录</Button>}
                  {api.moveMethod && ready && <Button size="small" onClick={() => begin({ kind: 'moveMethod', method: detail })}>移动</Button>}
                </Stack>
              </Stack>
            </Panel>
          </>}
        </Group>
      </Box>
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
