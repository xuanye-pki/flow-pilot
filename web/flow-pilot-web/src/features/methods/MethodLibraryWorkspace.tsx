import { useCallback, useEffect, useMemo, useRef, useState, type DragEvent, type FocusEvent, type KeyboardEvent, type MouseEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale, i18n } from '../../shared/i18n';
import {
  Alert, Box, Button, Card, Chip, Dialog, DialogActions, DialogContent, DialogTitle, IconButton, Menu, MenuItem, Stack,
  TextField,
  ToggleButton, ToggleButtonGroup, Typography, useMediaQuery,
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
import FolderOpenOutlinedIcon from '@mui/icons-material/FolderOpenOutlined';
import RestartAltOutlinedIcon from '@mui/icons-material/RestartAltOutlined';
import ScheduleOutlinedIcon from '@mui/icons-material/ScheduleOutlined';
import SearchOffOutlinedIcon from '@mui/icons-material/SearchOffOutlined';
import UnfoldLessOutlinedIcon from '@mui/icons-material/UnfoldLessOutlined';
import UnfoldMoreOutlinedIcon from '@mui/icons-material/UnfoldMoreOutlined';
import { SimpleTreeView } from '@mui/x-tree-view/SimpleTreeView';
import { TreeItem } from '@mui/x-tree-view/TreeItem';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, MethodFolder, MethodLibraryQuery, WavelengthScanMethodDetail, WavelengthScanMethodSummary } from './methodApi';
import { methodTypeLabel, methodTypeLabels } from './methodTypes';
import { methodLibraryCloneUnavailableReason, type NewMethodDraft } from './methodEditorStore';
import { NewMethodDialog } from './NewMethodDialog';
import { MethodFolderDeleteDialog } from './MethodFolderDeleteDialog';
import { MethodArchiveDialog, type ArchiveSessionState } from './MethodArchiveDialog';
import { folderChain, folderPath, methodFoldersKey, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { rememberFolder, type FolderId } from './methodFolderPreferences';
import { MethodLibraryGrid, sortLabels, type LibraryEntry, type LibrarySort, type MethodGridRow, type SortKey } from './MethodLibraryGrid';

export const methodsListKey = ['methods', 'list'] as const;
const pageSize = 25;
const statusLabelKeys = {
  draft: 'library.status.draft',
  published: 'library.status.published',
  modified: 'library.status.modified',
} as const;
const emptyFolders: MethodFolder[] = [];
const methodDragMime = 'application/x-flow-pilot-method';
const rootTreeId = 'method-folder-root';
const allTreeId = 'method-view-all';
const favoritesTreeId = 'method-view-favorites';
type LibraryScope = 'folder' | 'all' | 'favorites';
const methodDate = new Intl.DateTimeFormat('sv-SE', { dateStyle: 'short', timeStyle: 'short', hourCycle: 'h23' });
const entryNameStyle = {
  textAlign: 'left', justifyContent: 'flex-start', maxWidth: '100%', minWidth: 0, px: 0.25,
  color: 'text.primary', overflowWrap: 'anywhere', fontWeight: 550, fontSize: 13, lineHeight: 1.35, py: 0, minHeight: 0,
  '& .MuiButton-startIcon': { ml: 0, mr: '6px', color: 'primary.main', '& > svg': { fontSize: 15 } },
} as const;
const entryFocusStyle = {
  cursor: 'pointer',
  '&:focus-visible': { outline: '2px solid var(--wb-focus)', outlineOffset: '-2px' },
} as const;
const cardStyle = { ...entryFocusStyle, p: '10px 11px 8px', display: 'grid',
  gridTemplateRows: '36px 20px 28px 43px', gridTemplateColumns: 'minmax(0, 1fr)',
  minWidth: 0, gap: '6px', borderRadius: '4px',
  '&:hover': { borderColor: 'var(--wb-rule-strong)' },
  '&[data-selected="true"]': { bgcolor: 'var(--wb-selection)', boxShadow: 'inset 3px 0 var(--wb-accent)' },
} as const;
const cardNameStyle = {
  ...entryNameStyle, alignItems: 'flex-start', alignSelf: 'start',
  '& .MuiButton-startIcon': { ...entryNameStyle['& .MuiButton-startIcon'], mt: '2px', flexShrink: 0 },
  '& .method-library-card-label': {
    minWidth: 0, display: '-webkit-box', WebkitBoxOrient: 'vertical', WebkitLineClamp: 2,
    overflow: 'hidden', overflowWrap: 'anywhere', whiteSpace: 'normal',
  },
} as const;
const cardSingleLine = { minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } as const;
const compactControl = {
  '& .MuiInputBase-root': { height: 31, borderRadius: 'var(--wb-radius)', fontSize: 12 },
  '& .MuiOutlinedInput-input': { py: 0.75, px: 1.125 },
} as const;
const viewToggle = {
  border: '1px solid var(--wb-rule)', p: '2px 7px', minHeight: 26, gap: '5px', fontSize: 12,
  '&.Mui-selected': { color: 'primary.main', bgcolor: 'var(--wb-selection)', borderColor: 'var(--wb-selection-border)', fontWeight: 650 },
} as const;
const toolbarButton = { minHeight: 31, px: 1.125, fontSize: 12 } as const;
const treeLabel = (label: string, count?: number, Icon = FolderOutlinedIcon) => (
  <Stack direction="row" sx={{ alignItems: 'center', gap: '6px', minHeight: 27 }}>
    <Icon sx={{ fontSize: 14, color: 'text.secondary', flex: 'none' }} />
    <Typography component="span" noWrap title={label} sx={{ flex: 1, minWidth: 0, fontSize: 12, lineHeight: 1.25 }}>{label}</Typography>
    {count !== undefined && <Typography component="span" aria-label={i18n.t('methods:library.methodCountAria', { count })} variant="caption"
      sx={{ color: 'text.secondary', fontSize: 11, fontVariantNumeric: 'tabular-nums', flexShrink: 0 }}>{count}</Typography>}
  </Stack>
);
const version = (row: WavelengthScanMethodSummary) =>
  row.latestPublishedRevisionNumber == null ? `r${row.draftVersion}` : `V${row.latestPublishedRevisionNumber} / r${row.draftVersion}`;

function draftStatusKey(row: WavelengthScanMethodSummary) {
  if (row.latestPublishedRevisionNumber == null) return 'library.status.draft' as const;
  return row.hasUnpublishedChanges ? 'library.status.modified' as const : 'library.status.published' as const;
}

function acquisitionOverview(detail: WavelengthScanMethodDetail): [string, string][] {
  const configuration = detail.configuration;
  switch (configuration.methodType) {
    case 'Scan': {
      const a = configuration.acquisition ?? configuration.referenceAcquisition;
      if (!a) return [];
      const mode = a.measurementMode === 'Absorbance' ? i18n.t('methods:library.overview.modeAbsorbance')
        : a.measurementMode === 'PercentTransmittance' ? i18n.t('methods:library.overview.modeTransmittance') : a.measurementMode;
      return [
        [i18n.t('methods:library.overview.wavelengthRange'), `${a.startWavelengthNm}–${a.endWavelengthNm} nm`],
        [i18n.t('methods:library.overview.slitInterval'), `${a.slitBandwidthNm} / ${a.intervalNm} nm`],
        [i18n.t('methods:library.overview.measurementMode'), mode],
      ];
    }
    case 'ScanningQuant': {
      const a = configuration.acquisition;
      return [
        [i18n.t('methods:library.overview.wavelengthRange'), `${a.startWavelengthNm}–${a.endWavelengthNm} nm`],
        [i18n.t('methods:library.overview.interval'), `${a.intervalNm} nm`],
        [i18n.t('methods:library.overview.speed'), `${a.speedNmPerMin} nm/min`],
        [i18n.t('methods:library.overview.analyticalWavelength'), `${configuration.analyticalWavelengthNm} nm`],
      ];
    }
    case 'WavelengthProgram':
    case 'WavelengthQuant':
      return [[i18n.t('methods:library.overview.discreteWavelengths'), configuration.wavelengths.map(({ wavelengthNm }) => wavelengthNm).join(' / ') + ' nm']];
    case 'TimeDrive':
      return [[i18n.t('methods:library.overview.wavelength'), `${configuration.wavelengthNm} nm`], [i18n.t('methods:library.overview.duration'), `${configuration.durationSeconds} s`]];
    case 'ThermalDenaturation':
      return [[i18n.t('methods:library.overview.wavelength'), `${configuration.wavelengthNm} nm`], [i18n.t('methods:library.overview.thermalStages'), String(configuration.ramp.length)]];
  }
}

type Operation =
  | { kind: 'createFolder' }
  | { kind: 'renameFolder' | 'moveFolder'; folder: MethodFolder }
  | { kind: 'moveMethod'; method: WavelengthScanMethodSummary };

type EntryMenu = LibraryEntry & { anchor: HTMLElement; position?: { top: number; left: number } };

const titleKeys: Record<Operation['kind'], 'library.operationTitles.createFolder' | 'library.operationTitles.renameFolder' | 'library.operationTitles.moveFolder' | 'library.operationTitles.moveMethod'> = {
  createFolder: 'library.operationTitles.createFolder',
  renameFolder: 'library.operationTitles.renameFolder',
  moveFolder: 'library.operationTitles.moveFolder',
  moveMethod: 'library.operationTitles.moveMethod',
};

export interface MethodLibraryWorkspaceProps {
  api: MethodApiClient;
  dense?: boolean;
  onOpenMethod: (method: { methodId: string; name: string }) => void;
  onNewMethod: (draft: NewMethodDraft) => void;
  checkArchiveSession?: (methodId: string) => Promise<ArchiveSessionState>;
  onMethodArchived?: (methodId: string) => void | Promise<void>;
}

export function MethodLibraryWorkspace({ api, dense = false, onOpenMethod, onNewMethod, checkArchiveSession, onMethodArchived }: MethodLibraryWorkspaceProps) {
  const { t } = useTranslation('methods');
  const client = useQueryClient();
  const compactWorkspace = useMediaQuery('(max-width: 1380px)');
  const [search, setSearch] = useState('');
  const [type, setType] = useState('');
  const [status, setStatus] = useState('');
  const [scope, setScope] = useState<LibraryScope>('all');
  const [view, setView] = useState<'table' | 'cards'>('table');
  const [sort, setSort] = useState<LibrarySort>({ field: 'name', direction: 'asc' });
  const [page, setPage] = useState(0);
  const [favoriteFilter, setFavoriteFilter] = useState(false);
  const pendingHeaderFocus = useRef<{ key: string; field: SortKey; source: HTMLElement; cancel: AbortController }>(undefined);
  const cancelHeaderFocus = useCallback(() => {
    pendingHeaderFocus.current?.cancel.abort();
    pendingHeaderFocus.current = undefined;
  }, []);
  useEffect(() => cancelHeaderFocus, [cancelHeaderFocus]);

  const [activeFolder, setActiveFolder] = useState<FolderId>(null);
  const searchInput = useRef<HTMLInputElement>(null);
  const [expanded, setExpanded] = useState<string[]>();
  const [foldersOpen, setFoldersOpen] = useState(true);
  const [detailsOpen, setDetailsOpen] = useState(true);
  const folderWidth = useRef<number>(undefined);
  const detailWidth = useRef<number>(undefined);
  const [detailId, setDetailId] = useState<string>();
  const [detailFolderId, setDetailFolderId] = useState<string>();
  const [menu, setMenu] = useState<EntryMenu>();
  const [newOpen, setNewOpen] = useState(false);
  const [cloneSource, setCloneSource] = useState<WavelengthScanMethodSummary>();
  const [operation, setOperation] = useState<Operation>();
  const [destination, setDestination] = useState<FolderId>();
  const [destinationFilter, setDestinationFilter] = useState('');
  const [showPath, setShowPath] = useState(false);
  const [folderName, setFolderName] = useState('');
  const [actionError, setActionError] = useState('');
  const [working, setWorking] = useState(false);
  const [deletingFolder, setDeletingFolder] = useState<MethodFolder>();
  const [archivingMethod, setArchivingMethod] = useState<WavelengthScanMethodSummary>();
  const draggedFolder = useRef<MethodFolder | undefined>(undefined);
  const draggedMethod = useRef<{ row: WavelengthScanMethodSummary; button: HTMLElement; marker: string }>(undefined);
  const [dropTarget, setDropTarget] = useState<FolderId>();
  const [rootDropOpen, setRootDropOpen] = useState(false);
  const [dragError, setDragError] = useState('');
  const folderPermissions = useQuery({
    queryKey: ['method-folder-permissions'],
    queryFn: () => api.getFolderPermissions?.() ?? Promise.resolve({ canDelete: false }),
    enabled: Boolean(api.getFolderPermissions),
    retry: false,
  });
  const canDeleteFolder = Boolean(api.deleteFolder && api.getFolderDeleteImpact && folderPermissions.isSuccess && folderPermissions.data?.canDelete);
  const query = search.trim();
  const filtered = Boolean(query || type || status || favoriteFilter);
  const global = scope !== 'folder';
  const onlyFavorites = scope === 'favorites' || favoriteFilter;
  const hasFolders = Boolean(api.listFolders);
  const folderQuery = useQuery({
    queryKey: methodFoldersKey,
    queryFn: () => api.listFolders?.() ?? Promise.resolve(emptyFolders),
    enabled: hasFolders,
  });
  const folders = folderQuery.data ?? emptyFolders;
  const ready = !hasFolders || folderQuery.isSuccess;
  const parentIds = new Set(folders.map((folder) => folder.parentFolderId));
  const initiallyExpanded = [rootTreeId, ...folders.filter((folder) => parentIds.has(folder.folderId)).map((folder) => folder.folderId)];
  const expandedFolders = expanded ?? initiallyExpanded;
  const expandedFolderSet = new Set(expandedFolders);
  const allFoldersExpanded = initiallyExpanded.every((id) => expandedFolderSet.has(id));
  const toggleFolderExpansionLabel = allFoldersExpanded ? t('library.collapseAllFolders') : t('library.expandAllFolders');
  const folderId = folders.some((folder) => folder.folderId === activeFolder) ? activeFolder : null;
  const breadcrumb = folderChain(folders, folderId);
  const browseQuery = useMemo<MethodLibraryQuery>(() => ({
    Query: query || undefined, FolderOnly: !global, FolderId: !global ? folderId ?? undefined : undefined,
    MethodType: type || undefined, Status: status || undefined, FavoritesOnly: onlyFavorites,
    Sort: sort.field, Descending: sort.direction === 'desc', Page: page, PageSize: pageSize,
  }), [query, global, folderId, type, status, onlyFavorites, sort, page]);
  const browseFocusKey = JSON.stringify([scope, browseQuery]);
  const changeSort = useCallback((field: SortKey, keyboardHeader?: HTMLElement) => {
    cancelHeaderFocus();
    if (keyboardHeader) {
      const doc = keyboardHeader.ownerDocument;
      const cancel = new AbortController();
      const key = JSON.stringify([scope, {
        ...browseQuery, Sort: field, Descending: sort.field === field && sort.direction === 'asc', Page: 0,
      }]);
      pendingHeaderFocus.current = { key, field, source: keyboardHeader, cancel };
      const listenerOptions = { capture: true, signal: cancel.signal };
      // Only a keyboard sort awaiting its own result may return focus. New user intent wins.
      doc.addEventListener('pointerdown', cancelHeaderFocus, listenerOptions);
      doc.addEventListener('focusin', (event) => {
        if (event.target !== keyboardHeader && event.target !== doc.body) cancelHeaderFocus();
      }, listenerOptions);
      doc.addEventListener('keydown', (event) => {
        if (event.key === 'Tab' || event.key === 'Escape') cancelHeaderFocus();
      }, listenerOptions);
      doc.defaultView?.addEventListener('blur', cancelHeaderFocus, { signal: cancel.signal });
    }
    setSort(old => ({ field, direction: old.field === field && old.direction === 'asc' ? 'desc' : 'asc' }));
    setPage(0);
  }, [browseQuery, cancelHeaderFocus, scope, sort]);
  const listQuery = useQuery({
    queryKey: [...methodsListKey, 'library', browseQuery],
    queryFn: () => {
      if (!api.browseLibrary) throw new Error(t('library.serviceUnavailable'));
      return api.browseLibrary(browseQuery);
    },
  });
  const result = listQuery.data;
  const rows = result?.items.map(item => item.method) ?? [];
  const byId = new Map(result?.items.map(item => [item.method.methodId, item]));
  const canFavorite = !!(result?.canFavorite && api.setFavorite);
  const canArchive = !!(result?.canArchive && api.archiveMethod && api.getMethodArchivePreview && checkArchiveSession);
  const pageCount = Math.max(1, Math.ceil((result?.totalCount ?? 0) / pageSize));
  useEffect(() => {
    if (result && page >= pageCount) setPage(pageCount - 1);
  }, [page, pageCount, result]);
  const favoriteMutation = useMutation({
    mutationFn: ({ id, value }: { id: string; value: boolean }) => {
      if (!api.setFavorite) throw new Error(t('library.favoriteServiceUnavailable'));
      return api.setFavorite(id, value);
    },
    onSuccess: async () => {
      if (onlyFavorites) setPage(0);
      await client.invalidateQueries({ queryKey: methodsListKey });
    },
  });
  const childFolders = (id: FolderId) => folders.filter((folder) => (folder.parentFolderId ?? null) === id)
    .sort((a, b) => a.name.localeCompare(b.name, getActiveLocale()));
  const children = global || filtered || page > 0 ? [] : childFolders(folderId);
  const detailFolder = children.find((folder) => folder.folderId === detailFolderId);
  const detail = detailFolder ? undefined : rows.find((row) => row.methodId === detailId) ?? rows[0];
  const noInspectorSelection = !detail && !detailFolder;
  const detailQuery = useQuery({
    queryKey: ['methods', 'library-inspector', detail?.methodId, detail?.draftVersion],
    queryFn: () => api.getMethod(detail!.methodId),
    enabled: detailsOpen && Boolean(detail),
  });
  const folderCounts = result?.folderCounts ?? [];
  const counts = new Map(folderCounts.map(row => [row.folderId, row.methodCount]));
  const favoriteCount = folderCounts.reduce((sum, row) => sum + row.favoriteCount, 0);
  const totalMethods = folderCounts.reduce((sum, row) => sum + row.methodCount, 0);
  const branchCounts = new Map(counts);
  for (const [id, count] of counts) {
    for (const ancestor of folderChain(folders, id).slice(0, -1)) {
      branchCounts.set(ancestor.folderId, (branchCounts.get(ancestor.folderId) ?? 0) + count);
    }
  }
  const methodCount = (id: FolderId, includeDescendants = false) => result
    ? (includeDescendants ? branchCounts : counts).get(id) ?? 0 : undefined;
  const wantsName = operation?.kind === 'createFolder' || operation?.kind === 'renameFolder';
  const wantsDestination = operation?.kind !== 'renameFolder';
  function clearFilters() { setSearch(''); setType(''); setStatus(''); setFavoriteFilter(false); setPage(0); }
  function clearDetail() { setDetailId(undefined); setDetailFolderId(undefined); }
  function openQuickView(next: Exclude<LibraryScope, 'folder'>) {
    if (scope !== next) { clearDetail(); setPage(0); }
    setFavoriteFilter(false);
    setScope(next);
  }
  function selectMethod(id: string) { setDetailId(id); setDetailFolderId(undefined); }
  function selectFolder(id: string) { setDetailFolderId(id); setDetailId(undefined); }
  function toggleFavorite(id: string) {
    if (!canFavorite || favoriteMutation.isPending) return;
    favoriteMutation.mutate({ id, value: !byId.get(id)?.isFavorite });
  }

  function disabledReason(id: FolderId) {
    if (operation?.kind === 'moveMethod' && id === (operation.method.folderId ?? null)) return t('library.alreadyInFolder');
    if (operation?.kind === 'moveFolder') {
      const source = operation.folder;
      if (id === (source.parentFolderId ?? null)) return t('library.alreadyInParent');
      if (folderChain(folders, id).some((folder) => folder.folderId === source.folderId)) return t('library.cannotMoveIntoSelf');
    }
    return undefined;
  }

  function begin(op?: Operation, defaultParent = folderId) {
    setDestinationFilter('');
    setShowPath(false);
    setActionError('');
    setFolderName(op?.kind === 'renameFolder' ? op.folder.name : '');
    setDestination(op?.kind === 'createFolder' ? defaultParent : undefined);
    if (op) setOperation(op);
    else { setCloneSource(undefined); setNewOpen(true); }
  }

  function beginMethodMove(method: WavelengthScanMethodSummary, target?: FolderId) {
    begin({ kind: 'moveMethod', method });
    setDestination(target);
  }

  function readLibraryConflict(error: unknown, original: Operation): Operation | undefined {
    if (!(error instanceof ApiError) || error.code !== 'MethodLibraryVersionConflict') return undefined;
    const current = error.problem?.extensions;
    if (typeof current?.currentLibraryVersion !== 'number') return undefined;
    if (original.kind === 'moveMethod') {
      const method = current?.currentMethod as WavelengthScanMethodSummary | undefined;
      if (method?.methodId === original.method.methodId && method.libraryVersion === current?.currentLibraryVersion)
        return { kind: 'moveMethod', method };
    } else if (original.kind === 'renameFolder' || original.kind === 'moveFolder') {
      const folder = current?.currentFolder as MethodFolder | undefined;
      if (folder?.folderId === original.folder.folderId && folder.libraryVersion === current?.currentLibraryVersion)
        return { kind: original.kind, folder };
    }
    return undefined;
  }

  function currentLibraryLabel(current: Operation) {
    if (current.kind === 'moveMethod')
      return `v${current.method.libraryVersion} · ${folderPath(folders, current.method.folderId ?? null)}`;
    if (current.kind === 'renameFolder' || current.kind === 'moveFolder')
      return `v${current.folder.libraryVersion} · ${current.folder.name} · ${folderPath(folders, current.folder.parentFolderId ?? null)}`;
    return '';
  }

  async function submitOperation() {
    if (!operation || working || (wantsName && !folderName.trim()) ||
      (wantsDestination && (destination === undefined || disabledReason(destination)))) return;
    setWorking(true);
    setActionError('');
    try {
      const parent = destination ?? null;
      if (operation.kind === 'createFolder' && api.createFolder) await api.createFolder(folderName.trim(), parent);
      else if (operation.kind === 'renameFolder' && api.renameFolder) await api.renameFolder(operation.folder.folderId, folderName.trim(), operation.folder.libraryVersion);
      else if (operation.kind === 'moveFolder' && api.moveFolder) await api.moveFolder(operation.folder.folderId, parent, operation.folder.libraryVersion);
      else if (operation.kind === 'moveMethod' && api.moveMethod && typeof operation.method.libraryVersion === 'number')
        await api.moveMethod(operation.method.methodId, parent, operation.method.libraryVersion);
      else { setActionError(t('library.operationUnsupported')); return; }
      if (wantsDestination) rememberFolder(parent);
      setOperation(undefined);
      await Promise.all([
        client.invalidateQueries({ queryKey: methodFoldersKey }),
        client.invalidateQueries({ queryKey: methodsListKey }),
      ]);
    } catch (error) {
      const current = readLibraryConflict(error, operation);
      if (current) {
        setOperation(current);
        setActionError(t('library.conflictPreserved', { current: currentLibraryLabel(current) }));
        await Promise.all([
          client.invalidateQueries({ queryKey: methodFoldersKey }),
          client.invalidateQueries({ queryKey: methodsListKey }),
        ]);
      } else {
        setActionError(error instanceof ApiError ? error.message : t('library.operationFailed'));
      }
    } finally {
      setWorking(false);
    }
  }

  function openFolder(id: FolderId, keepDetails = false) {
    if (global || id !== folderId) {
      if (!keepDetails) clearDetail();
      setPage(0);
    }
    if (global) setFavoriteFilter(false);
    setScope('folder');
    setActiveFolder(id);
    const ancestors = folderChain(folders, id).slice(0, -1).map((folder) => folder.folderId);
    setExpanded((old) => [...new Set([...(old ?? initiallyExpanded), rootTreeId, ...ancestors])]);
  }

  const canDropFolder = (id: FolderId) => {
    const source = draggedFolder.current;
    return source && !working && (source.parentFolderId ?? null) !== id &&
      !folderChain(folders, id).some((ancestor) => ancestor.folderId === source.folderId);
  };
  const canDragMethod = (row: WavelengthScanMethodSummary) =>
    hasFolders && foldersOpen && ready && listQuery.isSuccess && Boolean(api.moveMethod) &&
    !working && !menu && !operation && !newOpen && !deletingFolder && !archivingMethod &&
    Number.isSafeInteger(row.libraryVersion) && (row.libraryVersion ?? 0) > 0;
  const canDropMethod = (id: FolderId) => {
    const source = draggedMethod.current;
    return source && source.button.isConnected && canDragMethod(source.row) && (source.row.folderId ?? null) !== id &&
      (id === null || folders.some(folder => folder.folderId === id));
  };
  const resetDrag = () => {
    draggedFolder.current = undefined;
    draggedMethod.current = undefined;
    setDropTarget(undefined);
    setRootDropOpen(false);
  };
  async function dropFolder(event: DragEvent, id: FolderId) {
    const method = draggedMethod.current;
    if (method) {
      event.preventDefault();
      event.stopPropagation();
      const allowed = canDropMethod(id) && method.button.ownerDocument === event.currentTarget.ownerDocument
        && event.dataTransfer.getData(methodDragMime) === method.marker;
      resetDrag();
      if (allowed) beginMethodMove(method.row, id);
      return;
    }
    const source = draggedFolder.current;
    if (!source) return;
    event.preventDefault();
    event.stopPropagation();
    const allowed = canDropFolder(id);
    resetDrag();
    if (!api.moveFolder || !allowed) return;
    setWorking(true);
    setDragError('');
    try {
      await api.moveFolder(source.folderId, id, source.libraryVersion);
      rememberFolder(id);
      setExpanded((old) => [...new Set([...(old ?? initiallyExpanded), rootTreeId, ...folderChain(folders, id).map((part) => part.folderId)])]);
      await client.invalidateQueries({ queryKey: methodFoldersKey });
    } catch (error) {
      const current = readLibraryConflict(error, { kind: 'moveFolder', folder: source });
      if (current) {
        begin(current);
        setDestination(id);
        setActionError(t('library.conflictMove', { current: currentLibraryLabel(current) }));
      } else {
        setDragError(error instanceof ApiError ? error.message : t('library.moveFolderFailed'));
      }
      await client.invalidateQueries({ queryKey: methodFoldersKey });
    } finally {
      setWorking(false);
    }
  }
  const treeDropProps = (id: FolderId, folder?: MethodFolder) => ({
    draggable: Boolean(folder && api.moveFolder && !working),
    onDragStart: (event: DragEvent<HTMLDivElement>) => {
      if (!folder || !api.moveFolder || working) return;
      event.stopPropagation();
      draggedMethod.current = undefined;
      draggedFolder.current = folder;
      setRootDropOpen(folder.parentFolderId != null);
      event.dataTransfer.effectAllowed = 'move';
      event.dataTransfer.setData('application/x-flow-pilot-method-folder', folder.folderId);
      setDragError('');
    },
    onDragOver: (event: DragEvent<HTMLDivElement>) => {
      if (!draggedFolder.current && !draggedMethod.current) return;
      event.stopPropagation();
      if (!(draggedMethod.current ? canDropMethod(id) : canDropFolder(id))) {
        setDropTarget(undefined);
        event.dataTransfer.dropEffect = 'none';
        return;
      }
      event.preventDefault();
      event.dataTransfer.dropEffect = 'move';
      setDropTarget(id);
    },
    onDragLeave: (event: DragEvent<HTMLDivElement>) => {
      if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget)) {
        setDropTarget((old) => old === id ? undefined : old);
      }
    },
    onDrop: (event: DragEvent<HTMLDivElement>) => { void dropFolder(event, id); },
    onDragEnd: resetDrag,
    className: dropTarget === id ? 'method-folder-drop-target' : undefined,
  });

  const treeItems = (id: FolderId, seen = new Set<string>()): React.ReactNode => (
    childFolders(id).filter((item) => !seen.has(item.folderId)).map((item) => (
      <TreeItem key={item.folderId} itemId={item.folderId} aria-label={item.name}
        aria-description={methodCount(item.folderId, true) === undefined ? undefined : t('library.methodCountAria', { count: methodCount(item.folderId, true) })}
        label={treeLabel(item.name, methodCount(item.folderId, true))}
        slotProps={{ content: {
          ...treeDropProps(item.folderId, item),
          onContextMenu: (event) => {
            event.preventDefault();
            openEntryMenu({ folder: item }, event.currentTarget, { left: event.clientX, top: event.clientY });
          },
        } }}
        onKeyDown={(event) => {
          if (event.target !== event.currentTarget || (event.key !== 'ContextMenu' && !(event.shiftKey && event.key === 'F10'))) return;
          event.preventDefault();
          openEntryMenu({ folder: item }, event.currentTarget);
        }}>
        {treeItems(item.folderId, new Set([...seen, item.folderId]))}
      </TreeItem>
    ))
  );
  const picker = () => renderFolderPicker({
    folders, destination, current: folderId, filter: destinationFilter,
    setFilter: (value) => { setDestinationFilter(value); setShowPath(false); }, select: setDestination, disabledReason, showPath,
  });
  const open = (row: WavelengthScanMethodSummary) => onOpenMethod({ methodId: row.methodId, name: row.name });
  const modelForRow = (row: WavelengthScanMethodSummary) =>
    byId.get(row.methodId)?.instrumentModel || '—';
  const entryLabel = (label: string) => <Box component="span" className="method-library-card-label">{label}</Box>;
  const gridNameStyle = query ? {
    ...cardNameStyle, '& .method-library-card-label': {
      minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap',
    },
  } : cardNameStyle;
  const folderButton = (folder: MethodFolder, card = false) => (
    <Button startIcon={<FolderOutlinedIcon fontSize="small" />} onClick={(event) => { event.stopPropagation(); openFolder(folder.folderId); }}
      aria-label={t('library.openFolderAria', { name: folder.name })} title={folder.name} sx={card ? cardNameStyle : gridNameStyle}>
      {entryLabel(folder.name)}
    </Button>
  );
  const methodName = (row: WavelengthScanMethodSummary, card = false) => (
    <Button startIcon={<DescriptionOutlinedIcon fontSize="small" />} aria-label={t('library.openMethodAria', { name: row.name })}
      title={row.name} onClick={(event) => { event.stopPropagation(); selectMethod(row.methodId); open(row); }}
      draggable={canDragMethod(row)}
      onDragStart={(event) => {
        if (!canDragMethod(row)) { event.preventDefault(); return; }
        event.stopPropagation();
        const marker = crypto.randomUUID();
        draggedFolder.current = undefined;
        draggedMethod.current = { row, button: event.currentTarget, marker };
        event.dataTransfer.effectAllowed = 'move';
        event.dataTransfer.setData(methodDragMime, marker);
      }}
      onDragEnd={resetDrag}
      sx={card ? cardNameStyle : gridNameStyle}>
      {entryLabel(row.name)}
    </Button>
  );
  const methodMeta = (row: WavelengthScanMethodSummary, card = false) => {
    if (!global && !query) return null;
    const path = global ? folderPath(folders, row.folderId ?? null) : undefined;
    return <Typography variant="caption" title={path ? `${row.methodCode} · ${path}` : row.methodCode}
      sx={{
        pl: card ? 0 : '23px', fontSize: 11, lineHeight: 1.2, color: 'text.secondary', minWidth: 0,
        display: '-webkit-box', WebkitBoxOrient: 'vertical', WebkitLineClamp: 2, overflow: 'hidden',
        whiteSpace: 'normal', overflowWrap: 'anywhere',
      }}>
      <Box component="span" sx={{ whiteSpace: 'nowrap' }}>{row.methodCode}</Box>
      {path && <> · <Box component="span">{path}</Box></>}
    </Typography>;
  };
  const badge = (row: WavelengthScanMethodSummary) => {
    const statusKey = draftStatusKey(row);
    return (
      <Chip size="small" label={t(statusKey)} sx={{
        height: 20, borderRadius: '3px', fontSize: 11,
        bgcolor: statusKey === 'library.status.published' ? 'color-mix(in srgb, var(--wb-good) 10%, var(--wb-surface))'
          : row.latestPublishedRevisionNumber == null ? 'var(--wb-chrome)' : 'color-mix(in srgb, var(--wb-warning) 12%, var(--wb-surface))',
        color: statusKey === 'library.status.published' ? 'var(--wb-good)' : row.latestPublishedRevisionNumber == null ? 'var(--wb-muted)' : 'var(--wb-warning)',
        '& .MuiChip-label': { px: '6px' },
      }} />
    );
  };
  const modified = (row: WavelengthScanMethodSummary, inline = false) => {
    const date = new Date(row.updatedAtUtc);
    return (
      <Stack direction={inline ? 'row' : 'column'} sx={{ overflowWrap: 'anywhere',
        ...(inline && { alignItems: 'baseline', gap: '7px', minWidth: 0 }) }}>
        <Typography component="time" dateTime={Number.isNaN(date.getTime()) ? undefined : row.updatedAtUtc}
          sx={{ fontSize: inline ? 11 : 12, lineHeight: 1.3, ...(inline && { whiteSpace: 'nowrap', flexShrink: 0 }) }}>{Number.isNaN(date.getTime()) ? '—' : methodDate.format(date)}</Typography>
        <Typography variant="caption" color="text.secondary" sx={{ fontSize: 11, lineHeight: 1.25,
          ...(inline && { ...cardSingleLine, '&::before': { content: '"·"', pr: '6px' } }) }}>{row.updatedBy || t('common.unrecorded')}</Typography>
      </Stack>
    );
  };
  const entryLabelFor = (entry: LibraryEntry) => (entry.method ?? entry.folder).name;
  const selectEntry = (entry: LibraryEntry) => entry.method ? selectMethod(entry.method.methodId) : selectFolder(entry.folder.folderId);
  const openEntry = (entry: LibraryEntry) => entry.method ? open(entry.method) : openFolder(entry.folder.folderId);
  function openEntryMenu(entry: LibraryEntry, anchor: HTMLElement, position?: EntryMenu['position']) {
    selectEntry(entry);
    setMenu({ ...entry, anchor, position });
  }
  const rowSelect = (entry: LibraryEntry) => ({
    tabIndex: 0, 'aria-label': entryLabelFor(entry),
    onClick: () => selectEntry(entry),
    onFocus: (event: FocusEvent<HTMLElement>) => {
      if (event.currentTarget === event.target) selectEntry(entry);
    },
    onDoubleClick: (event: MouseEvent<HTMLElement>) => {
      if (!(event.target instanceof Element) || event.target.closest('button')) return;
      const selection = window.getSelection();
      if (selection?.rangeCount && event.currentTarget.contains(selection.anchorNode)) selection.removeAllRanges();
      selectEntry(entry);
      openEntry(entry);
    },
    onContextMenu: (event: MouseEvent<HTMLElement>) => {
      event.preventDefault();
      event.currentTarget.focus();
      openEntryMenu(entry, event.currentTarget, { left: event.clientX, top: event.clientY });
    },
    onKeyDown: (event: KeyboardEvent<HTMLElement>) => {
      if (event.currentTarget !== event.target) return;
      if (event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10')) {
        event.preventDefault();
        const anchor = event.currentTarget.querySelector<HTMLElement>('[aria-haspopup="menu"]') ?? event.currentTarget;
        openEntryMenu(entry, anchor);
      } else if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        selectEntry(entry);
        if (event.key === 'Enter') openEntry(entry);
      }
    },
  });
  const rowActions = (entry: LibraryEntry) => {
    const label = entryLabelFor(entry);
    const { method } = entry;
    const starred = method != null && byId.get(method.methodId)?.isFavorite;
    return (
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'flex-end' }}>
        {method && <IconButton size="small" aria-label={canFavorite ? t(starred ? 'library.unfavoriteAria' : 'library.favoriteAria', { name: label }) : t('library.signInToFavorite')}
          aria-pressed={!!starred} disabled={!canFavorite || favoriteMutation.isPending}
          title={canFavorite ? undefined : t('library.signInToFavorite')} color={starred ? 'warning' : 'default'} onClick={(event) => { event.stopPropagation(); toggleFavorite(method.methodId); }}>
          {starred ? <StarOutlinedIcon fontSize="small" /> : <StarBorderOutlinedIcon fontSize="small" />}
        </IconButton>}
        <IconButton size="small" aria-haspopup="menu" aria-label={t('library.moreActionsAria', { name: label })}
          onClick={(event) => { event.stopPropagation(); openEntryMenu(entry, event.currentTarget); }}>
          <MoreHorizOutlinedIcon fontSize="small" />
        </IconButton>
      </Stack>
    );
  };
  const gridRows: MethodGridRow[] = view === 'table' ? [
    ...children.map((folder): MethodGridRow => ({
      id: 'folder:' + folder.folderId, folder, selected: detailFolder?.folderId === folder.folderId,
      name: folderButton(folder), type: t('library.folderType'), model: '—', status: '—', version: '—', modified: '—', actions: rowActions({ folder }),
    })),
    ...rows.map((method): MethodGridRow => ({
      id: 'method:' + method.methodId, method, selected: detail?.methodId === method.methodId,
      name: <Stack sx={{ justifyContent: 'center', height: '100%', minWidth: 0 }}>{methodName(method)}{methodMeta(method)}</Stack>,
      type: methodTypeLabel(method.methodType), model: modelForRow(method), status: badge(method), version: version(method),
      modified: <Box sx={{ pt: '4px' }}>{modified(method)}</Box>, actions: rowActions({ method }),
    })),
  ] : [];
  const menuMethod = menu?.method;
  const cloneUnavailableReason = menuMethod && methodLibraryCloneUnavailableReason(menuMethod.methodType);
  const menuFolder = menu?.folder;
  const toolbarRow = { gap: 'var(--wb-space-sm)', flexWrap: 'wrap', alignItems: 'center' } as const;
  const panelHeader = { minHeight: 'var(--wb-panel-header)', px: 'var(--wb-inset)', gap: 0.5, alignItems: 'center',
    bgcolor: 'var(--wb-surface)', borderBottom: '1px solid var(--wb-rule)', flexShrink: 0 } as const;
  const scopeLabel = t(scope === 'all' ? 'library.allMethods' : scope === 'favorites' ? 'library.favorites' : 'library.currentFolderScope');
  const inspectorSection = {
    bgcolor: 'var(--wb-subtle)', border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)', p: 1,
  } as const;
  const noMethods = totalMethods === 0;
  const favoritesUnavailable = onlyFavorites && !result?.canFavorite;
  const noResults = listQuery.isSuccess && rows.length === 0 && children.length === 0;
  const noFilterMatches = noResults && filtered && !favoritesUnavailable;
  const emptyMessage = favoritesUnavailable ? t('library.emptySignInFavorites')
    : onlyFavorites ? t('library.emptyFavorites')
    : global || (folderId == null && noMethods) ? t('library.emptyLibrary') : t('library.emptyFolder');
  const showTable = view === 'table' && (gridRows.length > 0 || (filtered && !listQuery.isError));
  useEffect(() => {
    const pending = pendingHeaderFocus.current;
    if (pending && (pending.key !== browseFocusKey || view !== 'table' || listQuery.isError || (listQuery.isSuccess && !showTable))) {
      cancelHeaderFocus();
    }
  }, [browseFocusKey, cancelHeaderFocus, listQuery.isError, listQuery.isSuccess, showTable, view]);

  const restoreHeaderFocus = useCallback((field: SortKey, element: HTMLElement, revealColumn?: () => void) => {
    const pending = pendingHeaderFocus.current;
    if (!listQuery.isSuccess || !pending || pending.key !== browseFocusKey || field !== pending.field) return;
    cancelHeaderFocus();
    const doc = element.ownerDocument;
    if (element.isConnected && !pending.source.isConnected && doc.activeElement === doc.body && doc.hasFocus()) {
      revealColumn?.();
      element.focus({ preventScroll: Boolean(revealColumn) });
    }
  }, [browseFocusKey, cancelHeaderFocus, listQuery.isSuccess]);

  const emptyNotice = noResults && !noFilterMatches ? (
    <Alert severity="info" action={filtered && <Button size="small" onClick={clearFilters}>{t('library.clearFilters')}</Button>}>
      {emptyMessage}
    </Alert>
  ) : null;

  return (
    <Box className="wb-workspace" sx={{ height: '100%', overflow: 'hidden', bgcolor: 'background.paper' }}>
      <Group orientation="horizontal" style={{ height: '100%' }}>
        {hasFolders && foldersOpen && <>
          <Panel id="method-folders" defaultSize={folderWidth.current ?? (compactWorkspace ? 210 : 224)} minSize="150px" maxSize="35%"
            onResize={({ inPixels }) => { if (inPixels >= 150) folderWidth.current = inPixels; }}>
            <Stack sx={{ height: '100%', minWidth: 0, bgcolor: 'var(--wb-surface)' }}>
              <Stack direction="row" sx={{ ...panelHeader, '& .MuiIconButton-root': { width: 24, height: 24 } }}>
                <Typography variant="subtitle2" noWrap sx={{ flex: 1, minWidth: 0 }}>{t('library.folderTreeTitle')}</Typography>
                {api.createFolder && <IconButton size="small" aria-label={t('library.newFolderInTree')} title={t('library.newFolder')} disabled={!ready}
                  onClick={() => begin({ kind: 'createFolder' })}><AddOutlinedIcon fontSize="small" /></IconButton>}
                {initiallyExpanded.length > 1 && <IconButton size="small" aria-label={toggleFolderExpansionLabel}
                  title={toggleFolderExpansionLabel} disabled={!ready}
                  onClick={() => setExpanded(allFoldersExpanded ? [rootTreeId] : initiallyExpanded)}>
                  {allFoldersExpanded ? <UnfoldLessOutlinedIcon fontSize="small" /> : <UnfoldMoreOutlinedIcon fontSize="small" />}
                </IconButton>}
                <IconButton size="small" aria-label={t('library.hideFolders')} title={t('library.hideFolders')} onClick={() => setFoldersOpen(false)}>
                  <ChevronLeftOutlinedIcon fontSize="small" />
                </IconButton>
              </Stack>
              <Box sx={{ overflow: 'auto', flex: 1, p: '9px 7px' }}>
                <Typography component="h3" variant="caption" color="text.secondary" sx={{ px: 1, mb: '4px', fontWeight: 650 }}>{t('library.quickViews')}</Typography>
                <SimpleTreeView selectedItems={scope === 'all' ? allTreeId : scope === 'favorites' ? favoritesTreeId : folderId ?? rootTreeId}
                  expandedItems={expandedFolders} onExpandedItemsChange={(_, ids) => setExpanded(ids)}
                  onSelectedItemsChange={(_, id) => {
                    if (id === allTreeId) openQuickView('all');
                    else if (id === favoritesTreeId) openQuickView('favorites');
                    else if (id) openFolder(id === rootTreeId ? null : id);
                  }}
                  expansionTrigger="iconContainer" aria-label={t('library.folderTreeAria')} itemChildrenIndentation={14}
                  sx={{ '& .MuiTreeItem-content': { minHeight: 28, py: 0, pr: '7px', gap: '3px', position: 'relative' },
                    '& .MuiTreeItem-content[data-selected]': { bgcolor: 'var(--wb-selection)', color: 'var(--wb-accent)',
                      '&::before': { content: '""', position: 'absolute', inset: '4px auto 4px 0', width: 2, borderRadius: 1, bgcolor: 'var(--wb-accent)' } },
                    '& .MuiTreeItem-content.method-folder-drop-target': { bgcolor: 'var(--wb-selection)', outline: '1px solid var(--wb-accent)', outlineOffset: '-1px' },
                    '& .MuiTreeItem-label': { minWidth: 0 }, '& .MuiTreeItem-iconContainer': { width: 13 },
                    '& .MuiTreeItem-iconContainer > svg': { color: 'text.secondary', fontSize: 14 } }}>
                  <TreeItem itemId={allTreeId} aria-label={t('library.allMethods')} aria-description={result ? t('library.methodCountAria', { count: totalMethods }) : undefined} label={treeLabel(t('library.allMethods'), result ? totalMethods : undefined, FolderOpenOutlinedIcon)} />
                  <TreeItem itemId={favoritesTreeId} aria-label={t('library.favorites')} aria-description={result ? t('library.methodCountAria', { count: favoriteCount }) : undefined} label={treeLabel(t('library.favorites'), result ? favoriteCount : undefined, StarBorderOutlinedIcon)} />
                  <TreeItem itemId={rootTreeId} aria-label={t('library.methodFolders')} label={treeLabel(t('library.methodFolders'), methodCount(null))}
                    slotProps={{ content: treeDropProps(null) }}
                    sx={{ mt: 1, pt: 1, borderTop: '1px solid var(--wb-rule)' }}>{treeItems(null)}</TreeItem>
                </SimpleTreeView>
                {rootDropOpen && <Box {...treeDropProps(null)} role="presentation" sx={{
                  mt: 1, p: 0.75, border: '1px dashed var(--wb-rule-strong)', borderRadius: 'var(--wb-radius)',
                  color: 'text.secondary', '&.method-folder-drop-target': { borderColor: 'var(--wb-accent)', bgcolor: 'var(--wb-selection)' },
                }}><Typography variant="caption">{t('library.dropToRoot')}</Typography></Box>}
                {dragError && <Alert severity="error" onClose={() => setDragError('')}>{dragError}</Alert>}
                {folderQuery.isPending && <Typography role="status" variant="caption">{t('library.loadingFolders')}</Typography>}
              </Box>
            </Stack>
          </Panel>
          <Separator className="wb-splitter" aria-label={t('library.folderSplitterAria')} />
        </>}
        <Panel id="method-list" minSize="480px">
          <Stack sx={{ height: '100%', minWidth: 0, overflow: 'hidden' }}>
            <Stack component="header" sx={{ px: '12px', py: '7px', gap: '5px', borderBottom: '1px solid var(--wb-rule)' }}>
              <Typography component="h1" sx={{ position: 'absolute', width: '1px', height: '1px', overflow: 'hidden', clipPath: 'inset(50%)' }}>{t('library.title')}</Typography>
              <Stack direction="row" sx={{ ...toolbarRow, gap: '6px' }}>
                {hasFolders && !foldersOpen && <Button variant="outlined" size="small" onClick={() => setFoldersOpen(true)}>{t('library.showFolders')}</Button>}
                <TextField inputRef={searchInput} slotProps={{ htmlInput: { 'aria-label': t('library.searchLabel') } }} placeholder={t('library.searchLabel')} size="small"
                  value={search} onChange={(event) => { setSearch(event.target.value); setPage(0); }}
                  sx={{ ...compactControl, flex: '1 1 155px', minWidth: 120, maxWidth: 295 }} />
                {hasFolders && <TextField select size="small" value={scope} sx={{ ...compactControl, minWidth: 100 }}
                  slotProps={{ select: { 'aria-label': t('library.searchScopeLabel') } }}
                  onChange={(event) => {
                    const next = event.target.value as LibraryScope;
                    if (next === 'folder') openFolder(folderId);
                    else openQuickView(next);
                  }}>
                  <MenuItem value="folder">{t('library.currentFolderScope')}</MenuItem><MenuItem value="all">{t('library.allMethods')}</MenuItem><MenuItem value="favorites">{t('library.favorites')}</MenuItem>
                </TextField>}
                <TextField select size="small" value={type} sx={{ ...compactControl, minWidth: 96 }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': t('library.methodTypeFilter') } }} onChange={(event) => { setType(event.target.value); setPage(0); }}>
                  <MenuItem value="">{t('library.allTypes')}</MenuItem>
                  {Object.entries(methodTypeLabels).map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                </TextField>
                <TextField select size="small" value={status} sx={{ ...compactControl, minWidth: 96 }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': t('library.statusFilter') } }} onChange={(event) => { setStatus(event.target.value); setPage(0); }}>
                  <MenuItem value="">{t('library.allStatuses')}</MenuItem>
                  {Object.entries(statusLabelKeys).map(([value, key]) => <MenuItem key={value} value={value}>{t(key)}</MenuItem>)}
                </TextField>
                {filtered && <Button size="small" onClick={clearFilters}>{t('library.clearFilters')}</Button>}
              </Stack>
              <Stack direction="row" sx={{ ...toolbarRow, minHeight: 31, justifyContent: 'flex-end' }}>
                {hasFolders && <Stack direction="row" component="nav" sx={{ ...toolbarRow, gap: '4px',
                  flex: '1 1 112px', minWidth: 0, '& .MuiButton-root': { px: '3px', minHeight: 24, fontSize: 12 } }} aria-label={t('library.breadcrumbAria')}>
                  <Button size="small" onClick={() => openFolder(null)} sx={{ minWidth: 0 }}
                    aria-current={!global && folderId === null ? 'location' : undefined}>{t('library.title')}</Button>
                  {global
                    ? <Typography variant="caption" aria-current="location" sx={{ fontWeight: 650 }}>/ {scopeLabel}</Typography>
                    : breadcrumb.map((part) => <Button key={part.folderId} size="small" onClick={() => openFolder(part.folderId)}
                      aria-current={part.folderId === folderId ? 'location' : undefined}
                      sx={{ overflowWrap: 'anywhere', minWidth: 0, color: part.folderId === folderId ? 'text.primary' : undefined,
                        fontWeight: part.folderId === folderId ? 650 : undefined }}>/ {part.name}</Button>)}
                </Stack>}
                {view === 'cards' && <TextField select size="small" value={sort.field + ':' + sort.direction} sx={{ ...compactControl, minWidth: 100 }}
                  slotProps={{ select: { 'aria-label': t('library.sortOrderLabel') } }}
                  onChange={(event) => { const [field, direction] = event.target.value.split(':') as [SortKey, 'asc' | 'desc']; setSort({ field, direction }); setPage(0); }}>
                  {Object.entries(sortLabels).flatMap(([field, label]) => (['asc', 'desc'] as const).map((direction) =>
                    <MenuItem key={field + direction} value={field + ':' + direction}>{label} {direction === 'asc' ? '↑' : '↓'}</MenuItem>
                  ))}
                </TextField>}
                <ToggleButtonGroup exclusive size="small" value={view} aria-label={t('library.viewModeAria')}
                  sx={{ p: '2px', bgcolor: 'var(--wb-bg)', border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)' }}
                  onChange={(_, next: 'table' | 'cards' | null) => { if (next) setView(next); }}>
                  <ToggleButton value="table" sx={viewToggle}><ViewListOutlinedIcon sx={{ fontSize: 15 }} />{t('library.tableView')}</ToggleButton>
                  <ToggleButton value="cards" sx={viewToggle}><GridViewOutlinedIcon sx={{ fontSize: 15 }} />{t('library.cardsView')}</ToggleButton>
                </ToggleButtonGroup>
                <ToggleButton value="favorites" aria-label={t('library.favoritesOnlyAria')} size="small" selected={onlyFavorites}
                  disabled={!canFavorite} onChange={() => {
                    if (scope === 'favorites') openQuickView('all');
                    else { setFavoriteFilter(!favoriteFilter); setPage(0); }
                  }} sx={viewToggle}><StarBorderOutlinedIcon sx={{ fontSize: 15 }} /></ToggleButton>
                {api.createFolder && <Button variant="outlined" size="small" sx={toolbarButton} disabled={!ready} onClick={() => begin({ kind: 'createFolder' })}>{t('library.newFolder')}</Button>}
                <Button variant="contained" size="small" sx={toolbarButton} disabled={!ready} onClick={() => begin()}>{t('library.newMethod')}</Button>
                <ToggleButton value="details" size="small" selected={detailsOpen} onChange={() => setDetailsOpen(!detailsOpen)} sx={viewToggle}>
                  <VerticalSplitOutlinedIcon sx={{ fontSize: 15 }} />{t('library.details')}
                </ToggleButton>
              </Stack>
            </Stack>
            <Box role="region" aria-label={t('library.methodListRegion')} sx={{ flex: 1, minHeight: 0, minWidth: 0, overflow: 'auto',
              containerType: 'inline-size', containerName: 'method-results',
              ...(noFilterMatches ? { display: 'flex', flexDirection: 'column' } : {}) }}>
              <Stack component="div" direction="row" sx={{ ...panelHeader, justifyContent: 'space-between', minHeight: 27, px: '10px' }}>
                <Typography component="h2" variant="caption" sx={{ fontWeight: 650 }}>{global ? scopeLabel : breadcrumb.at(-1)?.name ?? t('library.title')}</Typography>
                {result && <Typography variant="caption" color="text.secondary">{t('library.methodCountAria', { count: result.totalCount })}</Typography>}
              </Stack>
              {folderQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void folderQuery.refetch()}>{t('library.retryFolders')}</Button>}>{t('library.foldersLoadFailed')}</Alert>}
              {favoriteMutation.isError && <Alert severity="error">{t('library.favoriteUpdateFailed', { message: favoriteMutation.error.message })}</Alert>}
              {listQuery.isPending && <Box sx={{ p: 'var(--wb-inset)' }} role="status">{t('library.loadingLibrary')}</Box>}
              {listQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void listQuery.refetch()}>{t('common.retry')}</Button>}>
                {t('library.loadFailed', { message: listQuery.error instanceof ApiError ? listQuery.error.message : t('library.serverUnreachable') })}
              </Alert>}
              {!showTable && emptyNotice}
              {view === 'table' ? showTable && <>
                <MethodLibraryGrid key={gridRows.length ? 'results' : 'headers-only'} rows={gridRows} sort={sort}
                  dense={dense} rowMetadata={global || Boolean(query)} onSort={changeSort} onSortHeaderReady={restoreHeaderFocus}
                  select={selectEntry} open={openEntry} menu={openEntryMenu} />
                {emptyNotice}
              </> : !noFilterMatches && (
                <Box aria-label={t('library.cardsAria')} sx={{
                  display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 238px), 1fr))',
                  gap: '9px', alignItems: 'start', alignContent: 'start', bgcolor: 'var(--wb-bg)', minHeight: '100%', p: '13px',
                  '@media (max-width: 1380px)': {
                    gridTemplateColumns: detailsOpen
                      ? 'repeat(auto-fill, minmax(min(100%, 260px), 1fr))'
                      : 'repeat(auto-fill, minmax(min(100%, 215px), 1fr))',
                  },
                }}>
                  {children.map((folder) => {
                    const count = methodCount(folder.folderId);
                    return (
                      <Card component="article" key={folder.folderId} variant="outlined" sx={cardStyle} data-selected={detailFolder?.folderId === folder.folderId}
                        {...rowSelect({ folder })}>
                        {folderButton(folder, true)}
                        <Typography variant="caption" color="text.secondary">{t('library.folderType')}</Typography>
                        <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 0.5 }}>
                          <Typography variant="caption" color="text.secondary" sx={cardSingleLine}>
                            {t('library.folderChildrenMeta', { count: childFolders(folder.folderId).length })}{count !== undefined && t('library.folderMethodsMeta', { count })}
                          </Typography>
                          {rowActions({ folder })}
                        </Stack>
                      </Card>
                    );
                  })}
                  {rows.map((row) => <Card component="article" key={row.methodId} variant="outlined" sx={cardStyle} data-selected={detail?.methodId === row.methodId}
                    {...rowSelect({ method: row })}>
                    {methodName(row, true)}
                    <Stack direction="row" sx={{ alignItems: 'center', minWidth: 0, gap: '5px' }}>
                      <Chip size="small" label={methodTypeLabel(row.methodType)} sx={{ height: 20, borderRadius: '3px', fontSize: 11,
                        bgcolor: 'var(--wb-chrome)', color: 'text.secondary', minWidth: 0, '& .MuiChip-label': { px: '6px' } }} />
                      {badge(row)}<Typography variant="caption" color="text.secondary" sx={{ ...cardSingleLine, flexShrink: 0 }}>{version(row)}</Typography>
                    </Stack>
                    <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', minWidth: 0, gap: 0.25 }}>
                      <Typography variant="caption" color="text.secondary" title={modelForRow(row)} sx={cardSingleLine}>{modelForRow(row)}</Typography>{rowActions({ method: row })}
                    </Stack>
                    <Box sx={{ borderTop: '1px solid var(--wb-rule)', pt: '4px', minWidth: 0 }}>
                      {modified(row, true)}
                      {methodMeta(row, true)}
                    </Box>
                  </Card>)}
                </Box>
              )}
              {noFilterMatches && <Stack sx={{ flex: 1, justifyContent: 'center', alignItems: 'center',
                gap: 'var(--wb-space-sm)', p: 'var(--wb-inset)', textAlign: 'center' }}>
                <SearchOffOutlinedIcon fontSize="small" aria-hidden="true" sx={{ color: 'text.secondary' }} />
                <Typography role="status" variant="body2" sx={{ fontWeight: 650 }}>{t('library.noMatches')}</Typography>
                <Button variant="outlined" size="small" startIcon={<RestartAltOutlinedIcon aria-hidden="true" />}
                  sx={{ color: 'text.primary', borderColor: 'var(--wb-rule-strong)' }}
                  onClick={() => { clearFilters(); searchInput.current?.focus(); }}>{t('library.clearFilters')}</Button>
              </Stack>}
            </Box>
            <Stack component="footer" direction="row" sx={{ px: 'var(--wb-inset)', py: 0.25, flexShrink: 0,
              alignItems: 'center', justifyContent: 'space-between', color: 'text.secondary', bgcolor: 'var(--wb-subtle)',
              borderTop: '1px solid var(--wb-rule)' }}>
              <Typography variant="caption">{t('library.footerSummary', { folders: children.length, methods: result?.totalCount ?? 0, scope: scopeLabel })}</Typography>
              {pageCount > 1 && <Stack direction="row" sx={{ alignItems: 'center', gap: 0.5 }}>
                <Button size="small" disabled={page <= 0} onClick={() => { clearDetail(); setPage(page - 1); }}>{t('common.previousPage')}</Button>
                <Typography variant="caption" aria-live="polite">{page + 1} / {pageCount}</Typography>
                <Button size="small" disabled={page + 1 >= pageCount} onClick={() => { clearDetail(); setPage(page + 1); }}>{t('common.nextPage')}</Button>
              </Stack>}
            </Stack>
          </Stack>
        </Panel>
        {detailsOpen && <>
          <Separator className="wb-splitter" aria-label={t('library.detailSplitterAria')} />
          <Panel id="method-details" defaultSize={detailWidth.current ?? (compactWorkspace ? 258 : 280)} minSize="200px" maxSize="55%"
            onResize={({ inPixels }) => { if (inPixels >= 200) detailWidth.current = inPixels; }}>
            <Stack component="aside" aria-label={t('library.inspectorLabel')} sx={{ height: '100%', minWidth: 0, bgcolor: 'var(--wb-surface)' }}>
              <Stack direction="row" sx={{ ...panelHeader, px: '10px' }}>
                <Typography variant="subtitle2" sx={{ flex: 1, fontWeight: 650 }}>{t('library.inspectorTitle')}</Typography>
                <IconButton size="small" aria-label={t('library.closeDetails')} title={t('library.closeDetails')} onClick={() => setDetailsOpen(false)}>
                  <CloseOutlinedIcon fontSize="small" />
                </IconButton>
              </Stack>
              <Stack spacing={1.25} sx={{ flex: 1, minHeight: 0, p: 'var(--wb-inset)', overflow: 'auto', overflowWrap: 'anywhere',
                ...(noInspectorSelection ? { justifyContent: 'center', alignItems: 'center', textAlign: 'center' } : {}) }}>
                {noInspectorSelection && <Stack spacing={0.5}>
                  <Typography variant="caption" sx={{ fontWeight: 650 }}>{t('library.noSelectionTitle')}</Typography>
                  <Typography variant="caption" color="text.secondary">{t('library.noSelectionHint')}</Typography>
                </Stack>}
                {detail && <>
                  <Typography component="h2" sx={{ fontSize: 15, lineHeight: 1.35, fontWeight: 650 }}>{detail.name}</Typography>
                  <Stack direction="row" sx={{ gap: 1, alignItems: 'center', flexWrap: 'wrap' }}>
                    {badge(detail)}
                    <Typography variant="caption">{version(detail)} · {detail.methodCode}</Typography>
                  </Stack>
                  {detail.description && <Typography variant="body2" color="text.secondary">{detail.description}</Typography>}
                  <Stack spacing={0.75} sx={inspectorSection}>
                    <Stack direction="row" sx={{ gap: 0.75, alignItems: 'start' }}>
                      <FolderOutlinedIcon fontSize="inherit" sx={{ mt: '3px', flexShrink: 0, color: 'text.secondary' }} />
                      <Typography variant="caption" sx={{ flex: 1 }}>{folderPath(folders, detail.folderId ?? null)}</Typography>
                      {hasFolders && (detail.folderId == null || folders.some((folder) => folder.folderId === detail.folderId)) &&
                        (global || folderId !== (detail.folderId ?? null)) &&
                        <Button size="small" onClick={() => openFolder(detail.folderId ?? null, true)} sx={{ minWidth: 'auto', flexShrink: 0, p: 0 }}>{t('library.goToFolder')}</Button>}
                    </Stack>
                    <Stack direction="row" sx={{ gap: 0.75, alignItems: 'start' }}>
                      <ScheduleOutlinedIcon fontSize="inherit" sx={{ mt: '3px', flexShrink: 0, color: 'text.secondary' }} />
                      {modified(detail)}
                    </Stack>
                  </Stack>
                  <Box component="section" aria-label={t('library.acquisitionOverview')}>
                    <Typography component="h3" variant="caption" sx={{ fontWeight: 650, mb: 0.5 }}>{t('library.acquisitionOverview')}</Typography>
                    <Box component="dl" sx={{ ...inspectorSection, m: 0, display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
                      gap: 1, fontSize: 12, '& dt': { color: 'text.secondary' }, '& dd': { m: 0, fontWeight: 550 } }}>
                      <Box><dt>{t('library.methodTypeLabel')}</dt><dd>{methodTypeLabel(detail.methodType)}</dd></Box>
                      <Box><dt>{t('library.instrumentLabel')}</dt><dd>{detailQuery.isPending ? t('common.loading') : detailQuery.isError
                        ? <Button size="small" onClick={() => void detailQuery.refetch()}>{t('library.retryInstrument')}</Button>
                        : modelForRow(detail)}</dd></Box>
                      {detailQuery.data && acquisitionOverview(detailQuery.data).map(([label, value]) =>
                        <Box key={label}><dt>{label}</dt><dd>{value}</dd></Box>)}
                    </Box>
                  </Box>
                </>}
                {detailFolder && <>
                  <Typography variant="subtitle1" component="h2">{detailFolder.name}</Typography>
                  <Typography variant="body2">{t('library.folderPathLabel', { path: folderPath(folders, detailFolder.folderId) })}</Typography>
                  <Typography variant="body2">{t('library.folderChildrenMeta', { count: childFolders(detailFolder.folderId).length })}{methodCount(detailFolder.folderId) !== undefined && t('library.folderMethodsMeta', { count: methodCount(detailFolder.folderId) })}</Typography>
                </>}
              </Stack>
              {(detail || detailFolder) && <Stack direction="row" sx={{ ...toolbarRow, p: '8px 10px', flexShrink: 0,
                borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
                {detail && <>
                  <Button size="small" variant="outlined" sx={{ flex: 1 }} onClick={() => open(detail)}>{t('library.openMethod')}</Button>
                  {api.moveMethod && ready && <Button size="small" onClick={() => beginMethodMove(detail)}>{t('common.move')}</Button>}
                  {canArchive && <Button size="small" color="error" onClick={() => setArchivingMethod(detail)}>{t('library.archive')}</Button>}
                </>}
                {detailFolder && <>
                  <Button size="small" variant="outlined" onClick={() => openFolder(detailFolder.folderId)}>{t('library.openFolder')}</Button>
                  {api.renameFolder && <Button size="small" onClick={() => begin({ kind: 'renameFolder', folder: detailFolder })}>{t('common.rename')}</Button>}
                  {api.moveFolder && <Button size="small" onClick={() => begin({ kind: 'moveFolder', folder: detailFolder })}>{t('common.move')}</Button>}
                  {canDeleteFolder && <Button size="small" color="error" onClick={() => setDeletingFolder(detailFolder)}>{t('common.delete')}</Button>}
                </>}
              </Stack>}
            </Stack>
          </Panel>
        </>}
      </Group>
      <Menu anchorEl={menu?.anchor} anchorReference={menu?.position ? 'anchorPosition' : 'anchorEl'}
        anchorPosition={menu?.position} open={Boolean(menu)} onClose={() => setMenu(undefined)}>
        {menuMethod && <MenuItem onClick={() => { setMenu(undefined); selectMethod(menuMethod.methodId); open(menuMethod); }}>{t('library.openMethod')}</MenuItem>}
        {menuMethod && api.browseLibrary && <MenuItem disabled={Boolean(cloneUnavailableReason)} onClick={() => {
          setMenu(undefined); begin(); setCloneSource(menuMethod);
        }}>{cloneUnavailableReason ? t('library.cloneMethodDisabled', { reason: cloneUnavailableReason }) : t('library.cloneMethod')}</MenuItem>}
        {menuMethod && global && (menuMethod.folderId == null || folders.some((item) => item.folderId === menuMethod.folderId)) &&
          <MenuItem onClick={() => { selectMethod(menuMethod.methodId); openFolder(menuMethod.folderId ?? null, true); setMenu(undefined); }}>{t('library.goToFolder')}</MenuItem>}
        {menuMethod && api.moveMethod && ready &&
          <MenuItem onClick={() => { setMenu(undefined); beginMethodMove(menuMethod); }}>{t('common.move')}</MenuItem>}
        {menuMethod && canArchive && <MenuItem sx={{ color: 'error.main' }}
          onClick={() => { setMenu(undefined); setArchivingMethod(menuMethod); }}>{t('library.archiveMethod')}</MenuItem>}
        {menuFolder && <MenuItem onClick={() => { setMenu(undefined); openFolder(menuFolder.folderId); }}>{t('library.openFolder')}</MenuItem>}
        {menuFolder && api.createFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'createFolder' }, menuFolder.folderId); }}>{t('library.newSubfolder')}</MenuItem>}
        {menuFolder && api.renameFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'renameFolder', folder: menuFolder }); }}>{t('common.rename')}</MenuItem>}
        {menuFolder && api.moveFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'moveFolder', folder: menuFolder }); }}>{t('common.move')}</MenuItem>}
        {menuFolder && canDeleteFolder && <MenuItem sx={{ color: 'error.main' }} onClick={() => { setMenu(undefined); setDeletingFolder(menuFolder); }}>{t('library.deleteFolder')}</MenuItem>}
      </Menu>
      {archivingMethod && api.getMethodArchivePreview && api.archiveMethod && checkArchiveSession &&
        <MethodArchiveDialog method={archivingMethod} getPreview={api.getMethodArchivePreview} archive={api.archiveMethod}
          checkSession={checkArchiveSession} onClose={() => setArchivingMethod(undefined)}
          onOpenMethod={() => { setArchivingMethod(undefined); open(archivingMethod); }}
          onArchived={() => {
            setArchivingMethod(undefined);
            void onMethodArchived?.(archivingMethod.methodId);
            if (detailId === archivingMethod.methodId) clearDetail();
            void Promise.all([
              client.invalidateQueries({ queryKey: methodsListKey }),
              client.invalidateQueries({ queryKey: ['methods', 'library-inspector', archivingMethod.methodId] }),
            ]);
          }} />}
      {deletingFolder && api.getFolderDeleteImpact && api.deleteFolder && <MethodFolderDeleteDialog
        folder={deletingFolder} folders={folders} getImpact={api.getFolderDeleteImpact} remove={api.deleteFolder}
        onClose={() => setDeletingFolder(undefined)}
        onRemoved={(impact) => {
          if (folderId !== null && impact.folderIds.includes(folderId)) openFolder(deletingFolder.parentFolderId ?? null);
          else if (detailFolderId && impact.folderIds.includes(detailFolderId)) clearDetail();
          setDeletingFolder(undefined);
          void Promise.all([
            client.invalidateQueries({ queryKey: methodFoldersKey }),
            client.invalidateQueries({ queryKey: methodsListKey }),
            client.invalidateQueries({ queryKey: ['methods', 'library-inspector'] }),
          ]);
        }} />}
      {newOpen && <NewMethodDialog api={api} initialSource={cloneSource} folders={folders} currentFolder={folderId}
        hasFolders={hasFolders} onClose={() => setNewOpen(false)}
        onCreate={(draft) => { setNewOpen(false); onNewMethod(draft); }} />}
      {operation && <Dialog open fullWidth maxWidth={wantsDestination ? 'sm' : 'xs'} aria-labelledby="method-library-operation-title"
        onClose={() => { if (!working) setOperation(undefined); }}
        onSubmit={(event) => { event.preventDefault(); void submitOperation(); }}
        slotProps={{ paper: { component: 'form', sx: { height: wantsDestination ? 'min(540px, calc(100dvh - 48px))' : undefined } } }}>
        <DialogTitle id="method-library-operation-title">{t(titleKeys[operation.kind])}</DialogTitle>
        <DialogContent dividers sx={{ display: 'flex', flexDirection: 'column', gap: 1, overflow: wantsDestination ? 'hidden' : 'auto' }}>
          {operation.kind === 'moveMethod' && <>
            <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{operation.method.name}</Typography>
            <Typography variant="caption" color="text.secondary">{t('library.moveMethodHint')}</Typography>
          </>}
          {operation.kind === 'moveFolder' && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{operation.folder.name}</Typography>}
          {wantsName && <TextField required label={t('library.folderNameLabel')} value={folderName} autoFocus onChange={(event) => setFolderName(event.target.value)}
            slotProps={{ htmlInput: { maxLength: 200 } }} />}
          {actionError && <Alert severity="error">{actionError}</Alert>}
          {wantsDestination && picker()}
        </DialogContent>
        <DialogActions>
          {wantsDestination && renderFolderDestination(folders, destination, t(operation.kind === 'createFolder' ? 'library.saveDestination' : 'library.moveDestination'), showPath, () => setShowPath(!showPath))}
          <Button disabled={working} onClick={() => setOperation(undefined)}>{t('common.cancel')}</Button>
          <Button type="submit" variant="contained" disabled={working || (wantsName && !folderName.trim()) || (wantsDestination && destination === undefined)}>
            {t(operation.kind === 'createFolder' ? 'common.create' : operation.kind === 'renameFolder' ? 'common.save' : 'common.move')}
          </Button>
        </DialogActions>
      </Dialog>}
    </Box>
  );
}
