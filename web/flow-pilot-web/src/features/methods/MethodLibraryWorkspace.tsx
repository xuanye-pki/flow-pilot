import { MethodLibraryActionDialog, type LibraryAction } from './MethodLibraryActionDialog';
import { processingStepLabel } from './processing/processingChains';
import { FormTextField } from '../../shared/ui/form';
import { draggable, dropTargetForElements } from '@atlaskit/pragmatic-drag-and-drop/element/adapter';
import { setCustomNativeDragPreview } from '@atlaskit/pragmatic-drag-and-drop/element/set-custom-native-drag-preview';
import { pointerOutsideOfPreview } from '@atlaskit/pragmatic-drag-and-drop/element/pointer-outside-of-preview';
import { useCallback, useEffect, useMemo, useRef, useState, type DragEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale, i18n } from '../../shared/i18n';
import {
  Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle, IconButton, Menu, MenuItem, Stack,
  Divider, InputAdornment, ListSubheader, Snackbar, Typography,
} from '@mui/material';
import {
  ArrowDownToLine, Check, CheckCircle2, ChevronDown, ChevronRight, FolderCheck, ChevronsDownUp, ChevronsUpDown, Copy, Ellipsis, Folder, FolderInput, FolderOpen,
  FolderPlus, GripVertical, PanelLeft, PanelRight, Plus, RotateCcw, Search, SearchX, Star, X, type LucideIcon,
} from 'lucide-react';
import ScheduleOutlinedIcon from '@mui/icons-material/ScheduleOutlined';
import { SimpleTreeView } from '@mui/x-tree-view/SimpleTreeView';
import { TreeItem } from '@mui/x-tree-view/TreeItem';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../infrastructure/http/apiError';
import type { MethodApiClient, MethodFolder, MethodLibraryQuery, WavelengthScanMethodDetail, WavelengthScanMethodSummary } from './methodApi';
import { methodTypeLabel, methodTypeLabels } from './methodTypes';
import { isControlledMethod } from './methodLifecycle';
import { methodLibraryCloneUnavailableReason, type NewMethodDraft } from './methodEditorStore';
import { NewMethodDialog } from './NewMethodDialog';
import { MethodFolderDeleteDialog } from './MethodFolderDeleteDialog';
import { MethodArchiveDialog, type ArchiveSessionState } from './MethodArchiveDialog';
import { folderChain, folderPath, methodFoldersKey, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { rememberFolder, type FolderId } from './methodFolderPreferences';
import { MethodLibraryGrid, type LibraryEntry, type LibrarySort, type MethodGridRow, type SortKey } from './MethodLibraryGrid';
import { isMethodLifecycleStatus, METHOD_STATUS_KEYS, MethodStatusBadge } from './MethodStatusBadge';

export const methodsListKey = ['methods', 'list'] as const;
const pageSize = 25;
const tabFavoritesKey = 'flow-pilot.method-library.tab-favorites';

function readTabFavorites(): string[] {
  try {
    const ids: unknown = JSON.parse(sessionStorage.getItem(tabFavoritesKey) ?? '[]');
    return Array.isArray(ids) ? [...new Set(ids.filter((id): id is string => typeof id === 'string'))] : [];
  } catch {
    return [];
  }
}
const toastButton = {
  minHeight: 24, height: 24, px: 1, fontSize: 12, fontWeight: 600,
  '&&:not(.Mui-disabled)': {
    color: 'var(--wb-good)', borderColor: 'color-mix(in srgb, var(--wb-good) 55%, transparent)',
    bgcolor: 'var(--wb-surface)',
    '&:hover': { borderColor: 'var(--wb-good)', bgcolor: 'var(--wb-surface)' },
  },
} as const;

function MoveToast({ message, onClose, onOpen, onUndo, working }: {
  message: string; onClose: () => void; onOpen?: () => void; onUndo?: () => void; working: boolean;
}) {
  const { t } = useTranslation('methods');
  const duration = onOpen || onUndo ? 5200 : 3600;
  return (
    <Snackbar open role="region" aria-label={t('library.notifications')}
      anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }} sx={{ mb: 3.5 }}
      autoHideDuration={duration} resumeHideDuration={duration}
      onClose={(_, reason) => { if (reason !== 'clickaway') onClose(); }}>
      <Alert severity="success" variant="outlined" role="status" aria-live="polite"
        icon={<CheckCircle2 size={16} aria-hidden="true" />}
        action={<Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', ml: 0.75 }}>
          {onOpen && <Button size="small" variant="outlined" sx={toastButton} onClick={onOpen}>{t('library.openFolder')}</Button>}
          {onUndo && <Button size="small" variant="outlined" sx={toastButton} disabled={working} onClick={onUndo}>{t('library.undoMove')}</Button>}
          <IconButton size="small" aria-label={t('library.closeNotification')} onClick={onClose}
            sx={{ width: 24, height: 24, color: 'var(--wb-muted)', '&:hover': { color: 'var(--wb-text)', bgcolor: 'action.hover' } }}>
            <X size={14} />
          </IconButton>
        </Stack>}
        sx={(theme) => ({
          maxWidth: 'min(620px, calc(100vw - 32px))', alignItems: 'center', py: 0.625, px: 1.25,
          borderRadius: 'var(--wb-radius)', bgcolor: 'var(--wb-good-bg)', color: 'var(--wb-text)',
          border: '1px solid', borderColor: 'color-mix(in srgb, var(--wb-good) 65%, var(--wb-rule))',
          borderLeftWidth: 3, borderLeftColor: 'var(--wb-good)',
          boxShadow: theme.palette.mode === 'dark' ? '0 8px 24px rgba(0, 0, 0, 0.48)' : '0 8px 24px rgba(32, 36, 45, 0.14)',
          '& .MuiAlert-icon': { color: 'var(--wb-good)', mr: 1, py: 0, alignItems: 'center' },
          '& .MuiAlert-message': { py: 0.25, fontWeight: 500, overflowWrap: 'anywhere' },
          '& .MuiAlert-action': { pt: 0, pl: 1, mr: -0.25, alignItems: 'center' },
        })}>
        {message}
      </Alert>
    </Snackbar>
  );
}

const emptyFolders: MethodFolder[] = [];
const methodDragMime = 'application/x-flow-pilot-method';
const rootTreeId = 'method-folder-root';
const allTreeId = 'method-view-all';
const favoritesTreeId = 'method-view-favorites';
type LibraryScope = 'folder' | 'all' | 'favorites';
const methodDate = new Intl.DateTimeFormat('sv-SE', { dateStyle: 'short', timeStyle: 'short', hourCycle: 'h23' });
const compactControl = {
  '& .MuiInputBase-root': { height: 'var(--wb-control)', borderRadius: 'var(--wb-radius)', fontSize: 12 },
  '& .MuiOutlinedInput-input': { py: 0.75, px: 1.125 },
} as const;
const toolbarButton = { minHeight: 'var(--wb-control)', textTransform: 'capitalize', px: 1.125, fontSize: 12 } as const;
function renderMethodPreview(container: HTMLElement, source: HTMLElement, name: string, badge: string) {
  // Atlaskit mounts the native preview outside the workbench theme scope.
  const theme = getComputedStyle(source);
  const pill = document.createElement('div');
  for (const token of ['--wb-radius', '--wb-selection-border', '--wb-surface', '--wb-text', '--wb-selection', '--wb-accent']) {
    pill.style.setProperty(token, theme.getPropertyValue(token));
  }
  Object.assign(pill.style, {
    display: 'inline-flex', alignItems: 'center', gap: '6px', maxWidth: '260px', padding: '5px 10px',
    borderRadius: 'var(--wb-radius, 4px)', border: '1px solid var(--wb-selection-border)',
    background: 'var(--wb-surface)', color: 'var(--wb-text)', fontFamily: theme.fontFamily,
    fontSize: '12.5px', fontWeight: '600', lineHeight: '1.3', boxShadow: '0 4px 12px rgba(0, 0, 0, 0.14)',
  });
  const tag = document.createElement('span');
  tag.textContent = badge;
  Object.assign(tag.style, {
    padding: '1px 5px', borderRadius: '3px', background: 'var(--wb-selection)',
    color: 'var(--wb-accent)', fontSize: '11px', fontWeight: '600', flexShrink: '0',
  });
  const title = document.createElement('span');
  title.textContent = name;
  Object.assign(title.style, { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' });
  pill.append(tag, title);
  container.append(pill);
}

const dropBadge = {
  display: 'inline-flex', alignItems: 'center', px: 0.625, height: 18, ml: 0.25,
  borderRadius: 'var(--wb-radius)', fontSize: 11, fontWeight: 600, lineHeight: 1, flexShrink: 0,
} as const;

const treeLabel = (label: string, count?: number, Icon: LucideIcon = Folder) => (
  <Stack direction="row" sx={{ alignItems: 'center', gap: '6px', minHeight: 'var(--wb-tree-row)' }}>
    <Icon size={14} style={{ flex: 'none' }} />
    <Typography component="span" noWrap title={label} sx={{ flex: 1, minWidth: 0, fontSize: 13, lineHeight: 'var(--wb-tree-row, 24px)' }}>{label}</Typography>
    {count !== undefined && <Typography component="span" aria-label={i18n.t('methods:library.methodCountAria', { count })} variant="caption"
      sx={{ color: 'text.secondary', fontSize: 11, fontVariantNumeric: 'tabular-nums', flexShrink: 0 }}>{count}</Typography>}
  </Stack>
);
const version = (row: WavelengthScanMethodSummary) =>
  `v${row.methodVersion ?? 1}`;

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
  const workspace = useRef<HTMLDivElement>(null);
  const toolbar = useRef<HTMLElement>(null);
  const [copyState, setCopyState] = useState<{ id: string; ok: boolean }>();
  useEffect(() => {
    if (!copyState) return;
    const timer = window.setTimeout(() => setCopyState(undefined), 1500);
    return () => window.clearTimeout(timer);
  }, [copyState]);
  useEffect(() => {
    if (!toolbar.current || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry) workspace.current?.style.setProperty('--wb-library-header', entry.target.getBoundingClientRect().height + 'px');
    });
    observer.observe(toolbar.current);
    return () => observer.disconnect();
  }, []);
  const [search, setSearch] = useState('');
  const [type, setType] = useState('');
  const [status, setStatus] = useState('');
  const [scope, setScope] = useState<LibraryScope>('all');
  const [sort, setSort] = useState<LibrarySort>({ field: 'name', direction: 'asc' });
  const [page, setPage] = useState(0);
  const [tabFavorites, setTabFavorites] = useState(readTabFavorites);
  const [storageFailed, setStorageFailed] = useState(false);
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
  const [dragSourceFolder, setDragSourceFolder] = useState<FolderId>();
  const [dropTarget, setDropTarget] = useState<FolderId>();
  const [rootDropOpen, setRootDropOpen] = useState(false);
  const [moveNotice, setMoveNotice] = useState<{
    method: WavelengthScanMethodSummary; previous: FolderId; restored: boolean;
  }>();
  const [feedback, setFeedback] = useState<{
    methodId: string; folderId: FolderId; restored: boolean; count: number; token: number;
  }>();
  useEffect(() => {
    if (!feedback) return;
    const timer = window.setTimeout(() => setFeedback(undefined), 2600);
    return () => window.clearTimeout(timer);
  }, [feedback]);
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
  const expandTarget = dropTarget && parentIds.has(dropTarget) && !expandedFolderSet.has(dropTarget) ? dropTarget : null;
  useEffect(() => {
    if (!expandTarget) return;
    const timer = window.setTimeout(() => setExpanded(old => [...(old ?? [rootTreeId]), expandTarget]), 550);
    return () => window.clearTimeout(timer);
  }, [expandTarget]);
  const allFoldersExpanded = initiallyExpanded.every((id) => expandedFolderSet.has(id));
  const toggleFolderExpansionLabel = allFoldersExpanded ? t('library.collapseAllFolders') : t('library.expandAllFolders');
  const folderId = folders.some((folder) => folder.folderId === activeFolder) ? activeFolder : null;
  const breadcrumb = folderChain(folders, folderId);
  const [archived, setArchived] = useState(false);
  const [action, setAction] = useState<LibraryAction>();
  const browseQuery = useMemo<MethodLibraryQuery>(() => ({
    ArchivedOnly: archived || undefined, Query: query || undefined, SearchMetadata: query ? true : undefined, FolderOnly: !global, FolderId: !global ? folderId ?? undefined : undefined,
    IncludeDescendants: !global && folderId != null ? true : undefined,
    LifecycleStatus: isMethodLifecycleStatus(status) ? status : undefined,
    Status: status === 'unpublished' ? 'draft' : status === 'published' || status === 'modified' ? status : undefined,
    MethodType: type || undefined, FavoritesOnly: onlyFavorites,
    Sort: sort.field, Descending: sort.direction === 'desc', Page: page, PageSize: pageSize,
  }), [archived, query, global, folderId, type, status, onlyFavorites, sort, page]);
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
    queryKey: [...methodsListKey, 'library', browseQuery, onlyFavorites ? tabFavorites : null],
    queryFn: async ({ signal }) => {
      if (!api.browseLibrary) throw new Error(t('library.serviceUnavailable'));
      const response = await api.browseLibrary(browseQuery);
      if (response.canFavorite || !onlyFavorites || !tabFavorites.length) return response;

      // Tab bookmarks are never sent as a user's personal favorites. Preserve server ordering across pages.
      const remaining = new Set(tabFavorites);
      const matches = [];
      for (let index = 0; remaining.size; index++) {
        signal.throwIfAborted();
        const batch = await api.browseLibrary({ ...browseQuery, FavoritesOnly: false, PageSize: 100, Page: index });
        if (batch.canFavorite) return api.browseLibrary(browseQuery);
        for (const item of batch.items) if (remaining.delete(item.method.methodId)) matches.push(item);
        if (!batch.items.length || (index + 1) * 100 >= batch.totalCount) break;
      }
      return { ...response, totalCount: matches.length, items: matches.slice(page * pageSize, (page + 1) * pageSize) };
    },
  });
  const result = listQuery.data;
  const rows = result?.items.map(item => item.method) ?? [];
  const byId = new Map(result?.items.map(item => [item.method.methodId, item]));
  const tabOnly = result?.canFavorite === false;
  const isFavorite = (id: string) => tabOnly ? tabFavorites.includes(id) : Boolean(byId.get(id)?.isFavorite);
  const canFavorite = !archived && (tabOnly || !!(result?.canFavorite && api.setFavorite));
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
  const detail = rows.find((row) => row.methodId === detailId) ?? rows[0];
  const detailQuery = useQuery({
    queryKey: ['methods', 'library-inspector', detail?.methodId, detail?.draftVersion],
    queryFn: () => api.getMethod(detail!.methodId),
    enabled: detailsOpen && Boolean(detail),
  });
  const config = detailQuery.data?.configuration;
  const processing = config?.processing;
  const activeSteps = processing ? [...processing.preProcessChain, ...processing.postProcessChain].filter(step => step.enabled) : [];
  const accessories = config?.accessories;
  const enabledAccessories = [
    accessories?.linearCellChanger?.enabled && t('accessories.title'),
    accessories?.legacyAutoSampler?.enabled && t('autoSampler.title'),
    accessories?.peltier?.enabled && accessories.peltier.kind,
    accessories?.sipper?.enabled && t('fluidics.sipperTitle'),
    accessories?.stirrer?.enabled && t('fluidics.stirrerTitle'),
  ].filter(Boolean);
  const folderCounts = result?.folderCounts ?? [];
  const counts = new Map(folderCounts.map(row => [row.folderId, row.methodCount]));
  const favoriteCount = tabOnly ? tabFavorites.length : folderCounts.reduce((sum, row) => sum + row.favoriteCount, 0);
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
  function clearDetail() { setDetailId(undefined); }
  const openQuickView = useCallback((next: Exclude<LibraryScope, 'folder'>) => {
    if (scope !== next) { clearDetail(); setPage(0); }
    setFavoriteFilter(false);
    setScope(next);
  }, [scope]);
  function selectMethod(id: string) { setDetailId(id); }
  function toggleFavorite(id: string) {
    if (!canFavorite || favoriteMutation.isPending) return;
    if (!tabOnly) {
      favoriteMutation.mutate({ id, value: !isFavorite(id) });
      return;
    }
    const next = isFavorite(id) ? tabFavorites.filter(item => item !== id) : [...tabFavorites, id];
    setTabFavorites(next);
    try {
      sessionStorage.setItem(tabFavoritesKey, JSON.stringify(next));
      setStorageFailed(false);
    } catch {
      setStorageFailed(true);
    }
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
    !archived && hasFolders && foldersOpen && ready && listQuery.isSuccess && Boolean(api.moveMethod) &&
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
    setDragSourceFolder(undefined);
    setDropTarget(undefined);
    setRootDropOpen(false);
  };
  async function moveDroppedMethod(row: WavelengthScanMethodSummary, target: FolderId, restored = false) {
    if (!api.moveMethod || working || row.libraryVersion == null) return;
    setWorking(true);
    setDragError('');
    try {
      const method = await api.moveMethod(row.methodId, target, row.libraryVersion);
      rememberFolder(target);
      setMoveNotice({ method, previous: row.folderId ?? null, restored });
      setFeedback(old => ({
        methodId: method.methodId, folderId: target, restored, token: (old?.token ?? 0) + 1,
        count: !restored && old?.folderId === target ? old.count + 1 : 1,
      }));
    } catch (error) {
      setMoveNotice(undefined);
      setFeedback(undefined);
      const current = readLibraryConflict(error, { kind: 'moveMethod', method: row });
      if (current) {
        begin(current);
        setDestination(target);
        setActionError(t('library.conflictMove', { current: currentLibraryLabel(current) }));
      } else {
        setDragError(error instanceof ApiError ? error.message : t('library.operationFailed'));
      }
    } finally {
      await Promise.all([
        client.invalidateQueries({ queryKey: methodsListKey }),
        client.invalidateQueries({ queryKey: ['methods', 'library-inspector', row.methodId] }),
        client.invalidateQueries({ queryKey: methodFoldersKey }),
      ]);
      setWorking(false);
    }
  }
  async function dropFolder(event: DragEvent, id: FolderId) {
    const method = draggedMethod.current;
    if (method) {
      event.preventDefault();
      event.stopPropagation();
      const allowed = canDropMethod(id) && method.button.ownerDocument === event.currentTarget.ownerDocument
        && event.dataTransfer.getData(methodDragMime) === method.marker;
      resetDrag();
      if (allowed) await moveDroppedMethod(method.row, id);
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
    ref: (element: HTMLDivElement | null) => {
      if (!element) return;
      return dropTargetForElements({
        element,
        canDrop: ({ source }) => draggedMethod.current?.button === source.element && Boolean(canDropMethod(id)),
        getDropEffect: () => 'move',
      });
    },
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
    onDragEnter: () => {
      if (canDropMethod(id)) setDropTarget(id);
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
    'data-drop-over': dropTarget === id || undefined,
    'data-drop-disabled': dragSourceFolder === id || undefined,
    'data-drop-success': dropTarget !== id && feedback?.folderId === id || undefined,
    className: dropTarget === id ? 'method-folder-drop-target' : undefined,
  });

  const treeItems = (id: FolderId, seen = new Set<string>()): React.ReactNode => (
    childFolders(id).filter((item) => !seen.has(item.folderId)).map((item) => {
      const over = dropTarget === item.folderId;
      const success = !over && feedback?.folderId === item.folderId ? feedback : undefined;
      const count = methodCount(item.folderId, true);
      return <TreeItem key={item.folderId} itemId={item.folderId} aria-label={item.name}
        aria-description={count === undefined ? undefined : t('library.methodCountAria', { count })}
        slots={{ collapseIcon: ChevronDown, expandIcon: ChevronRight }}
        label={<Stack direction="row" sx={{ alignItems: 'center', position: 'relative',
          '& > .MuiStack-root': { flex: 1, minWidth: 0 }, '& > .MuiIconButton-root': { position: 'absolute', right: 0, width: 22, height: 22, opacity: 0 } }}>
          {Array.from({ length: seen.size }, (_, level) => <Box key={level} aria-hidden="true"
            sx={{ position: 'absolute', left: -14 - 12 * (seen.size - level), top: 0, bottom: 0,
              width: '1px', bgcolor: 'var(--wb-rule)', pointerEvents: 'none' }} />)}
          {treeLabel(item.name, over || success ? undefined : count,
            success ? FolderCheck : over || expandedFolderSet.has(item.folderId) || (!global && folderId === item.folderId) ? FolderOpen : Folder)}
          {over && <Box component="span" sx={{ ...dropBadge, gap: 0.375, bgcolor: 'var(--wb-surface)',
            border: '1px solid var(--wb-selection-border)', color: 'var(--wb-accent)' }}>
            <ArrowDownToLine size={11} aria-hidden="true" />{t('library.dropBadge')}
          </Box>}
          {success && <Box key={success.token} sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.5,
            flexShrink: 0, fontVariantNumeric: 'tabular-nums' }}>
            <Box component="span" data-drop-success-badge="true" sx={{ ...dropBadge, gap: 0.25,
              bgcolor: 'var(--wb-good)', color: 'var(--wb-surface)',
              '@keyframes wbDropBadgePop': { from: { opacity: 0, transform: 'scale(0.72)' }, to: { opacity: 1, transform: 'scale(1)' } },
              '@media (prefers-reduced-motion: no-preference)': {
                animation: 'wbDropBadgePop 320ms linear(0, 0.45 15%, 1.08 35%, 0.97 55%, 1.01 75%, 1) both',
              } }}>
              <Check size={11} strokeWidth={2.5} aria-hidden="true" />
              {success.restored ? t('library.restored') : '+' + success.count}
            </Box>
            {count !== undefined && <Typography component="span" variant="caption"
              sx={{ color: 'var(--wb-good)', fontWeight: 600, minWidth: 12, textAlign: 'right' }}>{count}</Typography>}
          </Box>}
          <IconButton size="small" tabIndex={-1} aria-haspopup="menu" aria-label={t('library.moreActionsAria', { name: item.name })}
            onClick={event => { event.stopPropagation(); openEntryMenu({ folder: item }, event.currentTarget); }}>
            <Ellipsis size={14} />
          </IconButton>
        </Stack>}
        slotProps={{ content: {
          ...treeDropProps(item.folderId, item),
          onDoubleClick: (event) => {
            if (!parentIds.has(item.folderId) || (event.target as Element).closest('button, .MuiTreeItem-iconContainer')) return;
            setExpanded(expandedFolderSet.has(item.folderId)
              ? expandedFolders.filter(value => value !== item.folderId) : [...expandedFolders, item.folderId]);
          },
          style: { paddingLeft: 6 + seen.size * 12 },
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
      </TreeItem>;
    })
  );
  const picker = () => renderFolderPicker({
    folders, destination, current: folderId, filter: destinationFilter,
    setFilter: (value) => { setDestinationFilter(value); setShowPath(false); }, select: setDestination, disabledReason, showPath,
  });
  const open = (row: WavelengthScanMethodSummary) => onOpenMethod({ methodId: row.methodId, name: row.name });
  const modelForRow = (row: WavelengthScanMethodSummary) =>
    byId.get(row.methodId)?.instrumentModel || '—';
  const methodName = (row: WavelengthScanMethodSummary) => (
    <Button startIcon={<GripVertical size={13} />} aria-label={t('library.openMethodAria', { name: row.name })}
      title={[row.name, row.description, folderPath(folders, row.folderId ?? null)].filter(Boolean).join('\n')} onClick={(event) => { event.stopPropagation(); selectMethod(row.methodId); open(row); }}
      ref={(element: HTMLButtonElement | null) => {
        if (!element || !canDragMethod(row)) return;
        return draggable({
          element,
          getInitialData: () => ({ methodId: row.methodId }),
          onGenerateDragPreview: ({ nativeSetDragImage }) => {
            if (!nativeSetDragImage) return;
            setCustomNativeDragPreview({
              nativeSetDragImage, getOffset: pointerOutsideOfPreview({ x: '14px', y: '10px' }),
              render: ({ container }) => renderMethodPreview(container, element, row.name, t('library.dragBadge')),
            });
          },
        });
      }}
      onDragStart={(event) => {
        if (!canDragMethod(row)) { event.preventDefault(); return; }
        const marker = crypto.randomUUID();
        draggedFolder.current = undefined;
        draggedMethod.current = { row, button: event.currentTarget, marker };
        setDragSourceFolder(row.folderId ?? null);
        event.dataTransfer.effectAllowed = 'move';
        event.dataTransfer.setData(methodDragMime, marker);
      }}
      onDragEnd={resetDrag}
      sx={{ justifyContent: 'flex-start', textAlign: 'left', width: '100%', minWidth: 0, height: '100%', p: 0,
        color: 'text.primary', fontWeight: 600, fontSize: 13, lineHeight: 1.32, cursor: canDragMethod(row) ? 'grab' : 'pointer',
        '& .MuiButton-startIcon': { ml: 0, mr: 0.5, opacity: 0.28, flexShrink: 0 },
        '&:hover .MuiButton-startIcon': { opacity: 0.95 } }}>
      <Box component="span" sx={{ display: '-webkit-box', WebkitBoxOrient: 'vertical', WebkitLineClamp: 2,
        whiteSpace: 'normal', overflow: 'hidden', overflowWrap: 'anywhere' }}>
        {row.name}
        {query && <Typography component="span" variant="caption" color="text.secondary" sx={{ display: 'block' }}>{row.methodCode}</Typography>}
      </Box>
    </Button>
  );
  const modified = (row: WavelengthScanMethodSummary) => {
    const date = new Date(row.updatedAtUtc);
    const valid = !Number.isNaN(date.getTime());
    return <Stack sx={{ minWidth: 0 }} title={row.updatedAtUtc}>
      <Typography component="time" noWrap dateTime={valid ? row.updatedAtUtc : undefined}
        sx={{ fontSize: 12, lineHeight: 1.3, fontVariantNumeric: 'tabular-nums' }}>{valid ? methodDate.format(date) : '—'}</Typography>
      <Typography variant="caption" noWrap color="text.secondary" sx={{ lineHeight: 1.25 }}>{row.updatedBy || t('common.unrecorded')}</Typography>
    </Stack>;
  };
  const entryLabelFor = (entry: LibraryEntry) => (entry.method ?? entry.folder).name;
  const selectEntry = (entry: LibraryEntry) => entry.method && selectMethod(entry.method.methodId);
  const openEntry = (entry: LibraryEntry) => entry.method ? open(entry.method) : openFolder(entry.folder.folderId);
  function openEntryMenu(entry: LibraryEntry, anchor: HTMLElement, position?: EntryMenu['position']) {
    selectEntry(entry);
    setMenu({ ...entry, anchor, position });
  }
  const favoriteButton = (method: WavelengthScanMethodSummary, inspector = false) => {
    const starred = isFavorite(method.methodId);
    const label = !canFavorite ? t('library.signInToFavorite')
      : inspector ? t(starred ? 'library.removeFavorite' : 'library.addFavorite')
      : t(starred ? 'library.unfavoriteAria' : 'library.favoriteAria', { name: method.name });
    return <IconButton size="small" aria-label={label} title={tabOnly ? t('library.tabFavorite', { label }) : label} aria-pressed={starred}
      disabled={!canFavorite || favoriteMutation.isPending} sx={{ color: starred ? 'var(--wb-warning)' : 'var(--wb-muted)' }}
      onClick={(event) => { event.stopPropagation(); toggleFavorite(method.methodId); }}>
      <Star size={14} fill={starred ? 'currentColor' : 'none'} />
    </IconButton>;
  };
  const rowActions = (entry: LibraryEntry) => (
    <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'center' }}>
      <IconButton size="small" aria-haspopup="menu" aria-label={t('library.moreActionsAria', { name: entryLabelFor(entry) })}
        onClick={(event) => { event.stopPropagation(); openEntryMenu(entry, event.currentTarget); }}>
        <Ellipsis size={15} />
      </IconButton>
    </Stack>
  );
  const gridRows: MethodGridRow[] = rows.map((method) => ({
    id: 'method:' + method.methodId, method, selected: detail?.methodId === method.methodId,
    favorite: favoriteButton(method), name: methodName(method),
    type: <Chip size="small" label={methodTypeLabel(method.methodType)} sx={{ height: 20, fontSize: 11,
      borderRadius: 'var(--wb-radius)', bgcolor: 'var(--wb-subtle)', '& .MuiChip-label': { px: 0.75 } }} />,
    model: modelForRow(method), status: <MethodStatusBadge status={method.lifecycleStatus} />, version: version(method),
    modified: modified(method), actions: rowActions({ method }),
  }));
  const menuMethod = menu?.method;
  const cloneUnavailableReason = menuMethod && methodLibraryCloneUnavailableReason(menuMethod.methodType);
  const menuFolder = menu?.folder;
  const toolbarRow = { gap: 'var(--wb-space-sm)', flexWrap: 'wrap', alignItems: 'center' } as const;
  const panelHeader = { minHeight: 'var(--wb-library-header, 40px)', px: 'var(--wb-inset)', gap: 0.5, alignItems: 'center',
    bgcolor: 'var(--wb-surface)', borderBottom: '1px solid var(--wb-rule-header)', flexShrink: 0,
    '& .MuiTypography-subtitle2': { textTransform: 'capitalize' } } as const;
  const inspectorSection = {
    m: 0, display: 'grid', gap: 0.5, fontSize: 12, fontVariantNumeric: 'tabular-nums',
    '& > div': { display: 'grid', gridTemplateColumns: 'minmax(0, 2fr) minmax(0, 3fr)', gap: 1 },
    '& dt': { color: 'text.secondary' }, '& dd': { m: 0, textAlign: 'right', fontWeight: 500 },
  } as const;
  const sectionHeading = { textTransform: 'capitalize', fontWeight: 600, fontSize: 13, pb: 0.5, mb: 0.75, borderBottom: '1px solid var(--wb-rule)' };
  const favoriteFilterButton = useMemo(() => <IconButton size="small" aria-label={t('library.favoritesOnlyAria')} title={t('library.favoritesOnlyAria')}
    aria-pressed={onlyFavorites} disabled={!canFavorite} onClick={() => {
      if (scope === 'favorites') openQuickView('all');
      else { setFavoriteFilter(!favoriteFilter); setPage(0); }
    }}>
    <Star size={14} fill={onlyFavorites ? 'currentColor' : 'none'} />
  </IconButton>, [canFavorite, favoriteFilter, onlyFavorites, openQuickView, scope, t]);
  const noMethods = totalMethods === 0;
  const noResults = listQuery.isSuccess && rows.length === 0;
  const noFilterMatches = noResults && filtered;
  const emptyMessage = onlyFavorites ? t('library.emptyFavorites')
    : global || (folderId == null && noMethods) ? t('library.emptyLibrary') : t('library.emptyFolder');
  const showTable = !listQuery.isError && (listQuery.isSuccess || filtered);
  useEffect(() => {
    const pending = pendingHeaderFocus.current;
    if (pending && (pending.key !== browseFocusKey || listQuery.isError || (listQuery.isSuccess && !showTable))) {
      cancelHeaderFocus();
    }
  }, [browseFocusKey, cancelHeaderFocus, listQuery.isError, listQuery.isSuccess, showTable]);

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

  return (
    <Box ref={workspace} className="wb-workspace" sx={{ height: '100%', overflow: 'hidden', bgcolor: 'background.paper' }}>
      <Group orientation="horizontal" style={{ height: '100%' }}>
        {hasFolders && foldersOpen && <>
          <Panel id="method-folders" groupResizeBehavior="preserve-pixel-size" defaultSize={folderWidth.current ?? 244} minSize={200} maxSize={340}
            onResize={({ inPixels }) => { if (inPixels >= 200) folderWidth.current = inPixels; }}>
            <Stack sx={{ height: '100%', minWidth: 0, bgcolor: 'var(--wb-surface)' }}>
              <Stack direction="row" sx={{ ...panelHeader, '& .MuiIconButton-root': { width: 24, height: 24 } }}>
                <Typography variant="subtitle2" noWrap sx={{ flex: 1, minWidth: 0 }}>{t('library.folderTreeTitle')}</Typography>
                {api.createFolder && <IconButton size="small" aria-label={t('library.newFolderInTree')} title={t('library.newFolder')} disabled={!ready}
                  onClick={() => begin({ kind: 'createFolder' })}><FolderPlus size={14} /></IconButton>}
                {initiallyExpanded.length > 1 && <IconButton size="small" aria-label={toggleFolderExpansionLabel}
                  title={toggleFolderExpansionLabel} disabled={!ready}
                  onClick={() => setExpanded(allFoldersExpanded ? [rootTreeId] : initiallyExpanded)}>
                  {allFoldersExpanded ? <ChevronsDownUp size={14} /> : <ChevronsUpDown size={14} />}
                </IconButton>}
              </Stack>
              <Box sx={{ overflow: 'auto', flex: 1, p: 'var(--wb-inset)' }}>
                <Typography component="h3" variant="caption" color="text.secondary" sx={{ px: 1, mb: '4px', fontWeight: 650 }}>{t('library.quickViews')}</Typography>
                <SimpleTreeView selectedItems={scope === 'all' ? allTreeId : scope === 'favorites' ? favoritesTreeId : folderId ?? rootTreeId}
                  expandedItems={expandedFolders} onExpandedItemsChange={(_, ids) => setExpanded(ids)}
                  onSelectedItemsChange={(_, id) => {
                    if (id === allTreeId) openQuickView('all');
                    else if (id === favoritesTreeId) openQuickView('favorites');
                    else if (id) openFolder(id === rootTreeId ? null : id);
                  }}
                  expansionTrigger="iconContainer" aria-label={t('library.folderTreeAria')} itemChildrenIndentation={12}
                  sx={{ '& .MuiTreeItem-content': { minHeight: 'var(--wb-tree-row)', py: 0, pr: '6px', gap: '4px', mb: '2px', borderRadius: 'var(--wb-radius)', position: 'relative',
                      transition: 'background-color 150ms ease-out, color 150ms ease-out, opacity 100ms ease-out',
                      '&[data-drop-disabled]': { opacity: 0.45, cursor: 'not-allowed' },
                      '&:not([data-drop-over],[data-drop-success]):is(:hover,:focus-within) .MuiIconButton-root': { opacity: 1 },
                      '&:not([data-drop-over],[data-drop-success]):is(:hover,:focus-within):has(.MuiIconButton-root) .MuiTypography-caption': { opacity: 0 } },
                    '& .MuiTreeItem-content[data-selected]': { bgcolor: 'var(--wb-selection)', color: 'var(--wb-accent)',
                      '&::before': { content: '""', position: 'absolute', inset: '4px auto 4px 0', width: 2, borderRadius: 1, bgcolor: 'var(--wb-accent)' } },
                    '& .MuiTreeItem-content:is([data-drop-over],[data-drop-success])': {
                      outline: '2px solid currentColor', outlineOffset: '-2px',
                      '&::before': { display: 'none' },
                      '& .MuiIconButton-root': { visibility: 'hidden' },
                      '& .MuiTypography-root': { fontWeight: 600, color: 'inherit' },
                      '& .MuiTreeItem-iconContainer': { color: 'inherit' },
                      '&[data-drop-over]': { bgcolor: 'var(--wb-selection)', color: 'var(--wb-accent)' },
                      '&[data-drop-success]': { bgcolor: 'var(--wb-good-bg)', color: 'var(--wb-good)',
                        '@keyframes wbDropSuccessPulse': {
                          '0%': { boxShadow: '0 0 0 0 color-mix(in srgb, var(--wb-good) 55%, transparent)' },
                          '50%': { boxShadow: '0 0 0 6px transparent' }, '100%': { boxShadow: '0 0 0 0 transparent' },
                        },
                        '@media (prefers-reduced-motion: no-preference)': {
                          '&::after': { content: '""', position: 'absolute', inset: 0, pointerEvents: 'none',
                            borderRadius: 'inherit', animation: 'wbDropSuccessPulse 800ms ease-out' },
                        },
                      },
                    },
                    '& .MuiTreeItem-label': { minWidth: 0 }, '& .MuiTreeItem-iconContainer': { width: 18, height: 18, flexShrink: 0 },
                    '& .MuiTreeItem-iconContainer > svg': { width: 13, height: 13 },
                    '& .MuiTreeItem-content:not([data-selected],[data-drop-over],[data-drop-success]) svg': { color: 'var(--wb-muted)' },
                    '& .MuiTreeItem-content[data-selected] .MuiTypography-root': { color: 'inherit', fontWeight: 600 } }}>
                  <TreeItem sx={{ '& .MuiTreeItem-iconContainer': { display: 'none' } }} itemId={allTreeId} aria-label={t('library.allMethods')} aria-description={result ? t('library.methodCountAria', { count: totalMethods }) : undefined} label={treeLabel(t('library.allMethods'), result ? totalMethods : undefined, FolderOpen)} />
                  <TreeItem sx={{ '& .MuiTreeItem-iconContainer': { display: 'none' } }} itemId={favoritesTreeId} aria-label={t('library.favorites')} aria-description={result ? t('library.methodCountAria', { count: favoriteCount }) : undefined} label={treeLabel(t('library.favorites'), result ? favoriteCount : undefined, Star)} />
                  <TreeItem itemId={rootTreeId} aria-label={t('library.methodFolders')} label={<Typography component="span" variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>{t('library.methodFolders')}</Typography>}
                    slotProps={{ content: treeDropProps(null) }}
                    sx={{ mt: 1.25, pt: 1.25, borderTop: '1px solid var(--wb-rule)',
                      '& > .MuiTreeItem-content .MuiTreeItem-iconContainer': { display: 'none' } }}>{treeItems(null)}</TreeItem>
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
        <Panel id="method-list" minSize={380}>
          <Stack sx={{ height: '100%', minWidth: 0, overflow: 'hidden', containerType: 'inline-size' }}>
            <Stack ref={toolbar} component="header" direction="row" sx={{ ...toolbarRow, minHeight: 'var(--wb-toolbar)',
              flexShrink: 0, px: 'var(--wb-inset)', py: 0.5, gap: 0.75, borderBottom: '1px solid var(--wb-rule-header)' }}>
              <Typography component="h1" sx={{ position: 'absolute', width: '1px', height: '1px', overflow: 'hidden', clipPath: 'inset(50%)' }}>{t('library.title')}</Typography>
              {hasFolders && <IconButton size="small" aria-label={t(foldersOpen ? 'library.hideFolders' : 'library.showFolders')}
                aria-expanded={foldersOpen} onClick={() => setFoldersOpen(!foldersOpen)}><PanelLeft size={16} /></IconButton>}
              <Stack component="search" direction="row" sx={{ gap: 0.75, alignItems: 'center', flex: '1 1 400px', minWidth: 0,
                '@container (max-width: 640px)': { flexBasis: 364 }, '@container (max-width: 430px)': { flexBasis: 300 } }}>
                <FormTextField inputRef={searchInput} slotProps={{ htmlInput: { 'aria-label': t('library.searchLabel'), spellCheck: false },
                  input: { startAdornment: <InputAdornment position="start"><Search size={14} /></InputAdornment> } }}
                  placeholder={t('library.searchExample')} size="small" value={search}
                  onChange={(event) => { setSearch(event.target.value); setPage(0); }}
                  sx={{ ...compactControl, flex: '1 1 130px', minWidth: 0, maxWidth: 230 }} />
                <FormTextField select size="small" value={type} sx={{ ...compactControl, width: 146, flexShrink: 0, '@container (max-width: 640px)': { width: 124 } }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': t('library.methodTypeFilter') } }} onChange={(event) => { setType(event.target.value); setPage(0); }}>
                  <MenuItem value="">{t('library.allTypes')}</MenuItem>
                  {Object.entries(methodTypeLabels).map(([value, label]) => <MenuItem key={value} value={value}>{label}</MenuItem>)}
                </FormTextField>
                <FormTextField select size="small" value={status} sx={{ ...compactControl, width: 122, flexShrink: 0, '@container (max-width: 640px)': { width: 108 } }}
                  slotProps={{ select: { displayEmpty: true, 'aria-label': t('library.statusFilter') } }} onChange={(event) => { setStatus(event.target.value); setPage(0); }}>
                  <MenuItem value="">{t('library.allStatuses')}</MenuItem>
                  <ListSubheader>{t('library.methodStatus')}</ListSubheader>
                  {METHOD_STATUS_KEYS.map(value =>
                    <MenuItem key={value} value={value}><MethodStatusBadge status={value} /></MenuItem>)}
                  <ListSubheader>{t('library.publication')}</ListSubheader>
                  <MenuItem value="unpublished">{t('library.unpublished')}</MenuItem>
                  <MenuItem value="published">{t('library.publishedFilter')}</MenuItem>
                  <MenuItem value="modified">{t('library.modifiedSincePublication')}</MenuItem>
                </FormTextField>
              </Stack>
              <Stack direction="row" sx={{ ml: 'auto', alignItems: 'center', gap: 0.75 }}>
                {api.restoreMethod && <Button size="small" aria-pressed={archived} variant={archived ? 'outlined' : 'text'}
                  onClick={() => { clearDetail(); openQuickView('all'); setArchived(!archived); setPage(0); }}>{t('library.archivedOnly')}</Button>}
                {!archived && api.moveMethods && rows.length > 1 && <Button size="small"
                  onClick={() => setAction({ kind: 'moveMany', rows })}>{t('library.moveMany')}</Button>}
                <Button variant="contained" startIcon={<Plus size={14} />} sx={toolbarButton} disabled={!ready} onClick={() => begin()}>{t('library.newMethod')}</Button>
                <Divider orientation="vertical" flexItem />
                <IconButton size="small" aria-label={t(detailsOpen ? 'library.closeDetails' : 'library.details')}
                  aria-expanded={detailsOpen} onClick={() => setDetailsOpen(!detailsOpen)}><PanelRight size={16} /></IconButton>
              </Stack>
            </Stack>
            <Stack component="nav" direction="row" aria-label={t('library.breadcrumbAria')}
              sx={{ ...panelHeader, minHeight: 28, bgcolor: 'var(--wb-subtle)', gap: 1, overflow: 'hidden',
                '& .MuiButton-root': { p: 0, minWidth: 0, minHeight: 22, fontSize: 12, whiteSpace: 'nowrap' } }}>
              <Stack direction="row" sx={{ alignItems: 'center', gap: 0.25, minWidth: 0, flex: 1, overflow: 'hidden' }}>
                {scope === 'favorites' ? <Typography variant="caption" aria-current="location" sx={{ fontWeight: 600 }}>{t('library.favorites')}</Typography> : <>
                  <Button onClick={() => openQuickView('all')} aria-current={global ? 'location' : undefined}
                    sx={{ color: global ? 'text.primary' : 'text.secondary', fontWeight: global ? 600 : 400, flexShrink: 0 }}>{t('library.allMethods')}</Button>
                  {!global && !folderId && <Typography variant="caption" aria-current="location">/ {t('library.methodFolders')}</Typography>}
                  {!global && breadcrumb.map(part => <Stack direction="row" key={part.folderId} sx={{ alignItems: 'center', minWidth: 0 }}>
                    <ChevronRight size={12} style={{ flexShrink: 0 }} />
                    <Button onClick={() => openFolder(part.folderId)} aria-current={part.folderId === folderId ? 'location' : undefined}
                      sx={{ color: part.folderId === folderId ? 'text.primary' : 'text.secondary', fontWeight: part.folderId === folderId ? 600 : 400 }}>
                      <Typography variant="inherit" noWrap title={part.name} sx={{ maxWidth: 200 }}>{part.name}</Typography>
                    </Button>
                  </Stack>)}
                </>}
              </Stack>
              {filtered && <Button onClick={clearFilters}>{t('library.clearFilters')}</Button>}
              {result && <Typography variant="caption" color="text.secondary" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                {filtered || scope !== 'all' ? t('library.filteredCount', { count: result.totalCount, total: totalMethods })
                  : t('library.methodCountAria', { count: result.totalCount })}
              </Typography>}
            </Stack>
            <Stack role="region" aria-label={t('library.methodListRegion')} sx={{ flex: 1, minHeight: 0, minWidth: 0, overflow: 'auto',
              '& .method-library-cell': { display: 'flex', alignItems: 'center' },
              '& .ag-cell[col-id="favorite"], & .ag-cell[col-id="actions"]': { justifyContent: 'center' },
              '& .ag-header-cell[col-id="favorite"], & .ag-header-cell[col-id="actions"]': { px: 0 },
              '& .ag-header-cell[col-id="favorite"] .ag-header-cell-comp-wrapper': { justifyContent: 'center' },
              '& .ag-cell[col-id="version"]': { justifyContent: 'flex-end', fontVariantNumeric: 'tabular-nums' },
              '& .ag-cell-value': { minWidth: 0 } }}>
              {folderQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void folderQuery.refetch()}>{t('library.retryFolders')}</Button>}>{t('library.foldersLoadFailed')}</Alert>}
              {storageFailed && <Alert severity="warning">{t('library.tabStorageFailed')}</Alert>}
              {favoriteMutation.isError && <Alert severity="error">{t('library.favoriteUpdateFailed', { message: favoriteMutation.error.message })}</Alert>}
              {listQuery.isPending && <Box sx={{ p: 'var(--wb-inset)' }} role="status">{t('library.loadingLibrary')}</Box>}
              {listQuery.isError && <Alert severity="error" action={<Button size="small" onClick={() => void listQuery.refetch()}>{t('common.retry')}</Button>}>
                {t('library.loadFailed', { message: listQuery.error instanceof ApiError ? listQuery.error.message : t('library.serverUnreachable') })}
              </Alert>}
              {showTable && <MethodLibraryGrid key={gridRows.length ? 'results' : 'headers-only'} rows={gridRows} sort={sort}
                dense={dense} favoriteHeader={favoriteFilterButton} onSort={changeSort} onSortHeaderReady={restoreHeaderFocus}
                select={selectEntry} open={openEntry} menu={openEntryMenu} />}
              {noResults && <Stack sx={{ flex: 1, justifyContent: 'center', alignItems: 'center',
                gap: 'var(--wb-space-sm)', p: 3, textAlign: 'center' }}>
                <Box sx={{ display: 'flex', color: 'text.secondary' }}>
                  {noFilterMatches ? <SearchX size={24} /> : onlyFavorites ? <Star size={24} /> : <FolderOpen size={24} />}
                </Box>
                <Typography role="status" variant="body1" sx={{ fontWeight: 600 }}>
                  {noFilterMatches ? t('library.noMatches') : emptyMessage}
                </Typography>
                {filtered && <Button variant="outlined" size="small" startIcon={<RotateCcw size={14} />}
                  sx={{ color: 'text.primary', borderColor: 'var(--wb-rule-strong)' }}
                  onClick={() => { clearFilters(); searchInput.current?.focus(); }}>{t('library.clearFilters')}</Button>}
              </Stack>}
            </Stack>
            {pageCount > 1 && <Stack component="footer" direction="row" sx={{ px: 'var(--wb-inset)', py: 0.25, flexShrink: 0,
              alignItems: 'center', justifyContent: 'flex-end', gap: 0.5, bgcolor: 'var(--wb-subtle)', borderTop: '1px solid var(--wb-rule)' }}>
                <Button size="small" disabled={page <= 0} onClick={() => { clearDetail(); setPage(page - 1); }}>{t('common.previousPage')}</Button>
                <Typography variant="caption" aria-live="polite">{page + 1} / {pageCount}</Typography>
                <Button size="small" disabled={page + 1 >= pageCount} onClick={() => { clearDetail(); setPage(page + 1); }}>{t('common.nextPage')}</Button>
            </Stack>}
          </Stack>
        </Panel>
        {detailsOpen && <>
          <Separator className="wb-splitter" aria-label={t('library.detailSplitterAria')} />
          <Panel id="method-details" groupResizeBehavior="preserve-pixel-size" defaultSize={detailWidth.current ?? 310} minSize={260} maxSize={440}
            onResize={({ inPixels }) => { if (inPixels >= 260) detailWidth.current = inPixels; }}>
            <Stack component="aside" aria-label={t('library.inspectorLabel')} sx={{ height: '100%', minWidth: 0, bgcolor: 'var(--wb-surface)' }}>
              <Stack direction="row" sx={panelHeader}>
                <Typography variant="subtitle2" sx={{ flex: 1, fontWeight: 650 }}>{t('library.inspectorTitle')}</Typography>
              </Stack>
              <Stack sx={{ gap: 'var(--wb-field-gap)', flex: 1, minHeight: 0, p: 'var(--wb-inset)', overflow: 'auto', overflowWrap: 'anywhere',
                ...(!detail ? { justifyContent: 'center', alignItems: 'center' } : {}) }}>
                {!detail && <Typography variant="body2" sx={{ fontWeight: 600 }}>{t('library.noSelectionTitle')}</Typography>}
                {detail && <>
                  <Stack spacing={1}>
                    <Stack direction="row" sx={{ alignItems: 'flex-start', gap: 0.5 }}>
                      <Typography component="h2" sx={{ flex: 1, fontSize: 14, lineHeight: 1.35, fontWeight: 600 }}>{detail.name}</Typography>
                      <IconButton size="small" aria-label={t('library.copyName')} title={t('library.copyName')} onClick={async () => {
                        try {
                          await navigator.clipboard.writeText(detail.name);
                          setCopyState({ id: detail.methodId, ok: true });
                        } catch {
                          setCopyState({ id: detail.methodId, ok: false });
                        }
                      }}>
                        {copyState?.id === detail.methodId && copyState.ok ? <Check size={13} /> : <Copy size={13} />}
                      </IconButton>
                      {favoriteButton(detail, true)}
                    </Stack>
                    {copyState?.id === detail.methodId && !copyState.ok && <Alert severity="error">{t('library.copyFailed')}</Alert>}
                    <Stack direction="row" sx={{ gap: 0.75, alignItems: 'center', flexWrap: 'wrap' }}>
                      <MethodStatusBadge status={detail.lifecycleStatus} />
                      {detail.latestPublishedRevisionNumber != null && <Typography variant="caption" color="text.secondary">
                        {t(detail.hasUnpublishedChanges ? 'library.modifiedSincePublication' : 'library.publishedRevision')}
                      </Typography>}
                      <Typography variant="caption" color="text.secondary">{version(detail)} · {detail.latestPublishedRevisionNumber != null && `V${detail.latestPublishedRevisionNumber} / `}r{detail.draftVersion} · {detail.methodCode}</Typography>
                    </Stack>
                    {detail.description && <Typography variant="body2" color="text.secondary">{detail.description}</Typography>}
                    <Stack direction="row" sx={{ gap: 0.75, alignItems: 'start', color: 'text.secondary' }}>
                      <Folder size={13} style={{ marginTop: 2, flexShrink: 0 }} />
                      <Typography variant="caption" sx={{ flex: 1 }}>{folderPath(folders, detail.folderId ?? null)}</Typography>
                      {feedback?.methodId === detail.methodId && <Typography variant="caption" sx={{ color: 'var(--wb-good)' }}>
                        {t(feedback.restored ? 'library.restored' : 'library.moved')}
                      </Typography>}
                      {!archived && api.moveMethod && ready && <IconButton size="small" aria-label={t('common.move')} onClick={() => beginMethodMove(detail)}>
                        <FolderInput size={13} />
                      </IconButton>}
                    </Stack>
                    <Stack direction="row" sx={{ gap: 0.75, alignItems: 'start' }}>
                      <ScheduleOutlinedIcon sx={{ fontSize: 13, mt: '2px', color: 'text.secondary' }} />
                      {modified(detail)}
                    </Stack>
                  </Stack>
                  <Box component="section" aria-label={t('library.acquisitionOverview')}>
                    <Typography component="h3" sx={sectionHeading}>{t('library.acquisitionOverview')}</Typography>
                    <Box component="dl" sx={inspectorSection}>
                      <Box><dt>{t('library.methodTypeLabel')}</dt><dd>{methodTypeLabel(detail.methodType)}</dd></Box>
                      <Box><dt>{t('library.instrumentLabel')}</dt><dd>{detailQuery.isPending ? t('common.loading') : detailQuery.isError
                        ? <Button size="small" onClick={() => void detailQuery.refetch()}>{t('library.retryInstrument')}</Button>
                        : modelForRow(detail)}</dd></Box>
                      {detailQuery.data && acquisitionOverview(detailQuery.data).map(([label, value]) =>
                        <Box key={label}><dt>{label}</dt><dd>{value}</dd></Box>)}
                    </Box>
                  </Box>
                  {config && <Box component="section" aria-label={t('library.workflow')}>
                    <Typography component="h3" sx={sectionHeading}>{t('library.workflow')}</Typography>
                    <Box component="dl" sx={inspectorSection}>
                      <Box><dt>{t('library.samples')}</dt><dd>{config.sampleTemplate?.rows.length ?? t('common.notFilled')}</dd></Box>
                      <Box><dt>{t('library.accessorySummary')}</dt><dd>{enabledAccessories.join(' · ') || t('common.none')}</dd></Box>
                      <Box><dt>{t('library.processing')}</dt><dd>{activeSteps.map(processingStepLabel).join(' · ') || t('common.none')}</dd></Box>
                    </Box>
                  </Box>}
                </>}
              </Stack>
              {detail && <Box sx={{ display: 'grid', gridTemplateColumns: '1fr 1fr', p: 'var(--wb-inset)', gap: 1, flexShrink: 0,
                borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
                <Button variant="outlined" sx={{ fontWeight: 600, textTransform: 'capitalize',
                  '&&:not(.Mui-disabled)': { color: 'var(--wb-accent)', bgcolor: 'var(--wb-selection)',
                    borderColor: 'var(--wb-selection-border)',
                    '&:hover': { borderColor: 'var(--wb-accent)', bgcolor: 'var(--wb-selection)' } },
                }} onClick={() => open(detail)}>{t('library.openMethod')}</Button>
                <Button variant="outlined" disabled={!!methodLibraryCloneUnavailableReason(detail.methodType)}
                  title={methodLibraryCloneUnavailableReason(detail.methodType) ?? undefined}
                  onClick={() => { begin(); setCloneSource(detail); }}>{t('library.clone')}</Button>
              </Box>}
            </Stack>
          </Panel>
        </>}
      </Group>
      {moveNotice && <MoveToast key={moveNotice.method.methodId + ':' + moveNotice.method.libraryVersion}
        working={working} onClose={() => setMoveNotice(undefined)}
        message={t(moveNotice.restored ? 'library.restoreSuccess' : 'library.moveSuccess', {
          name: moveNotice.method.name, folder: folders.find(item => item.folderId === moveNotice.method.folderId)?.name
            ?? folderPath(folders, moveNotice.method.folderId ?? null),
        })}
        onOpen={!global && folderId === (moveNotice.method.folderId ?? null) ? undefined : () => {
          openFolder(moveNotice.method.folderId ?? null, true);
          selectMethod(moveNotice.method.methodId);
          setMoveNotice(undefined);
        }}
        onUndo={moveNotice.restored ? undefined : () => void moveDroppedMethod(moveNotice.method, moveNotice.previous, true)} />}
      <Menu anchorEl={menu?.anchor} anchorReference={menu?.position ? 'anchorPosition' : 'anchorEl'}
        anchorPosition={menu?.position} open={Boolean(menu)} onClose={() => setMenu(undefined)}>
        {menuMethod && <MenuItem onClick={() => { setMenu(undefined); selectMethod(menuMethod.methodId); open(menuMethod); }}>{t('library.openMethod')}</MenuItem>}
        {menuMethod && api.browseLibrary && <MenuItem disabled={Boolean(cloneUnavailableReason)} onClick={() => {
          setMenu(undefined); begin(); setCloneSource(menuMethod);
        }}>{cloneUnavailableReason ? t('library.cloneMethodDisabled', { reason: cloneUnavailableReason }) : t('library.cloneMethod')}</MenuItem>}
        {menuMethod && global && (menuMethod.folderId == null || folders.some((item) => item.folderId === menuMethod.folderId)) &&
          <MenuItem onClick={() => { selectMethod(menuMethod.methodId); openFolder(menuMethod.folderId ?? null, true); setMenu(undefined); }}>{t('library.goToFolder')}</MenuItem>}
        {menuMethod && !archived && api.moveMethod && ready &&
          <MenuItem onClick={() => { setMenu(undefined); beginMethodMove(menuMethod); }}>{t('common.move')}</MenuItem>}
        {menuMethod && canFavorite && <MenuItem disabled={favoriteMutation.isPending}
          onClick={() => { setMenu(undefined); toggleFavorite(menuMethod.methodId); }}>
          {t(isFavorite(menuMethod.methodId) ? 'library.removeFavorite' : 'library.addFavorite')}
        </MenuItem>}
        {menuMethod && archived && result?.canArchive && api.restoreMethod &&
          <MenuItem onClick={() => { setMenu(undefined); setAction({ kind: 'restoreMethod', method: menuMethod }); }}>{t('library.restoreMethod')}</MenuItem>}
        {menuMethod && !archived && menuMethod.latestPublishedRevisionNumber == null && !isControlledMethod(menuMethod) && canArchive && api.deleteUnpublished &&
          <MenuItem sx={{ color: 'error.main' }} onClick={() => { setMenu(undefined); setAction({ kind: 'deleteMethod', method: menuMethod }); }}>{t('library.deleteMethod')}</MenuItem>}
        {menuMethod && !archived && !isControlledMethod(menuMethod) && canArchive && <MenuItem sx={{ color: 'error.main' }}
          onClick={() => { setMenu(undefined); setArchivingMethod(menuMethod); }}>{t('library.archiveMethod')}</MenuItem>}
        {menuFolder && <MenuItem onClick={() => { setMenu(undefined); openFolder(menuFolder.folderId); }}>{t('library.openFolder')}</MenuItem>}
        {menuFolder && api.createFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'createFolder' }, menuFolder.folderId); }}>{t('library.newSubfolder')}</MenuItem>}
        {menuFolder && api.renameFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'renameFolder', folder: menuFolder }); }}>{t('common.rename')}</MenuItem>}
        {menuFolder && api.moveFolder && <MenuItem onClick={() => { setMenu(undefined); begin({ kind: 'moveFolder', folder: menuFolder }); }}>{t('common.move')}</MenuItem>}
        {menuFolder && canDeleteFolder && <MenuItem sx={{ color: 'error.main' }} onClick={() => { setMenu(undefined); setDeletingFolder(menuFolder); }}>{t('library.deleteFolder')}</MenuItem>}
      </Menu>
      {action && <MethodLibraryActionDialog action={action} folders={folders} api={api} checkSession={checkArchiveSession}
        onClose={() => setAction(undefined)} onDone={() => {
          setAction(undefined);
          clearDetail();
          if (action.kind === 'deleteMethod') void onMethodArchived?.(action.method.methodId);
          void client.invalidateQueries({ queryKey: methodsListKey });
          void client.invalidateQueries({ queryKey: ['methods', 'library-inspector'] });
        }} />}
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
          {wantsName && <FormTextField required label={t('library.folderNameLabel')} value={folderName} autoFocus onChange={(event) => setFolderName(event.target.value)}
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
