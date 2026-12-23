import { useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import {
  Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, FormControl, FormControlLabel,
  FormLabel, IconButton, List, ListItemButton, Radio, RadioGroup, Stack, TextField, ToggleButton,
  ToggleButtonGroup, Typography,
} from '@mui/material';
import CloseOutlinedIcon from '@mui/icons-material/CloseOutlined';
import NoteAddOutlinedIcon from '@mui/icons-material/NoteAddOutlined';
import { useQuery } from '@tanstack/react-query';
import type { MethodApiClient, MethodFolder, WavelengthScanMethodSummary } from './methodApi';
import { methodLibraryCloneUnavailableReason, nativeScanModel, readMethodLibraryClone, scanModels, type NewMethodDraft } from './methodEditorStore';
import type { FolderId } from './methodFolderPreferences';
import { folderPath, renderFolderDestination, renderFolderPicker } from './methodFolderUi';
import { methodTypeLabel, methodTypeLabels } from './methodTypes';
import { supportsOfflineThermal, thermalColumns } from './thermalRamp';
import { StagedMethodFolder } from './StagedMethodFolder';
import { hasSamplePreparation, isCleanManualConcentration } from './methodSampleTemplate';

interface NewMethodDialogProps {
  api: MethodApiClient;
  initialSource?: WavelengthScanMethodSummary;
  onClose: () => void;
  onCreate: (draft: NewMethodDraft) => void;
  folders: MethodFolder[];
  currentFolder: FolderId;
  hasFolders: boolean;
}

const cloneSourcePageSize = 25;

// Nothing is persisted here; a new method and any requested folder are created on the first draft save.
export function NewMethodDialog({
  api, initialSource, onClose, onCreate, folders, currentFolder: openingFolder, hasFolders,
}: NewMethodDialogProps) {
  const { t } = useTranslation('methods');
  const [mode, setMode] = useState<'blank' | 'clone' | 'import'>(initialSource ? 'clone' : 'blank');
  const [methodType, setMethodType] = useState<NewMethodDraft['methodType']>('Scan');
  const [model, setModel] = useState<typeof scanModels[number]>(nativeScanModel);
  const [source, setSource] = useState<WavelengthScanMethodSummary | undefined>(initialSource);
  const [sourceSearch, setSourceSearch] = useState('');
  const [sourcePage, setSourcePage] = useState(0);
  const [hasPagedSources, setHasPagedSources] = useState(false);
  const cloneSourcesRef = useRef<HTMLUListElement>(null);
  const clonePageFocus = useRef<HTMLButtonElement | null>(null);
  const queryText = sourceSearch.trim();
  const [blankName, setBlankName] = useState<string>();
  const [blankDescription, setBlankDescription] = useState('');
  const [cloneName, setCloneName] = useState(initialSource ? copyName(initialSource.name) : '');
  const [cloneDescription, setCloneDescription] = useState(initialSource?.description ?? '');
  // A library refresh can remove the opening folder; it must not retarget the dialog to root.
  const [currentFolder] = useState(openingFolder);
  const [destinationOverride, setDestinationOverride] = useState<FolderId>();
  const [destinationFilter, setDestinationFilter] = useState('');
  const [showPath, setShowPath] = useState(false);
  const [stageFolder, setStageFolder] = useState(false);
  const [newFolderName, setNewFolderName] = useState('');

  const cloneList = useQuery({
    queryKey: ['methods', 'list', 'clone-sources', queryText, sourcePage],
    queryFn: () => api.browseLibrary!({ Query: queryText || undefined, Page: sourcePage, PageSize: cloneSourcePageSize }),
    enabled: mode === 'clone' && !!api.browseLibrary,
  });
  const sourceTotal = cloneList.isSuccess ? cloneList.data.totalCount : undefined;
  const lastSourcePage = sourceTotal === undefined ? undefined : Math.max(0, Math.ceil(sourceTotal / cloneSourcePageSize) - 1);
  useEffect(() => {
    if (mode === 'clone' && lastSourcePage !== undefined && sourcePage > lastSourcePage)
      setSourcePage(lastSourcePage);
  }, [mode, sourcePage, lastSourcePage]);
  useEffect(() => {
    if (cloneSourcesRef.current) cloneSourcesRef.current.scrollTop = 0;
  }, [sourcePage, queryText]);
  useEffect(() => {
    if (mode !== 'clone' || cloneList.isFetching || !cloneList.isSuccess || sourcePage > (lastSourcePage ?? 0)) return;
    const from = clonePageFocus.current;
    clonePageFocus.current = null;
    if (from && document.activeElement === from)
      cloneSourcesRef.current?.querySelector<HTMLElement>('[data-clone-source]:not([aria-disabled="true"]):not(:disabled)')?.focus();
  }, [mode, sourcePage, lastSourcePage, cloneList.isFetching, cloneList.isSuccess]);
  const persisted = useQuery({
    queryKey: ['methods', 'clone-source', source?.methodId, source?.draftVersion],
    queryFn: () => api.getMethod(source!.methodId), enabled: mode === 'clone' && !!source,
    staleTime: 0,
  });
  const savedSource = source && persisted.data?.methodId === source.methodId &&
    persisted.data.draftVersion === source.draftVersion && persisted.data.configuration.methodType === source.methodType
    ? persisted.data : undefined;
  const preparedSource = hasSamplePreparation(savedSource?.configuration.sampleTemplate);
  const cloneCapabilities = useQuery({
    queryKey: ['methods', 'prepared-clone-capability'],
    queryFn: () => api.getCapabilities(),
    enabled: mode === 'clone' && preparedSource,
  });
  const preparedCloneCapabilities = cloneCapabilities.isError ? undefined : cloneCapabilities.data;
  const checkingPreparation = preparedSource && cloneCapabilities.fetchStatus !== 'idle';
  const cloneDraft = savedSource ? readMethodLibraryClone(savedSource, preparedCloneCapabilities) : undefined;
  const unavailableSource = persisted.isError || (persisted.isSuccess && !checkingPreparation && !cloneDraft);
  const cloneConfig = cloneDraft?.configuration;
  const needsThermalFields = cloneConfig?.methodType === 'ThermalDenaturation' &&
    cloneConfig.ramp.some(stage => thermalColumns.some(({ field }) => stage[field] == null));
  const importing = mode === 'import';
  const cloning = mode === 'clone';
  const suggestedName = `New_${methodType}`;
  const name = cloning ? cloneName : blankName ?? suggestedName;
  const submittedName = name.trim() || (cloning ? '' : suggestedName);
  const description = cloning ? cloneDescription : blankDescription;
  const cloneReady = Boolean(cloneDraft && persisted.isSuccess && persisted.fetchStatus === 'idle' && !checkingPreparation);
  // A folder move need not change draftVersion: only suggest the current, fully checked source path.
  const suggestedDestination = cloning ? cloneReady ? savedSource?.folderId ?? null : undefined : currentFolder;
  const requestedDestination = destinationOverride !== undefined ? destinationOverride : suggestedDestination;
  const destination = requestedDestination === null || folders.some(folder => folder.folderId === requestedDestination)
    ? requestedDestination : undefined;
  const canSubmit = !importing && !!submittedName && (!hasFolders || destination !== undefined) &&
    (!stageFolder || !!newFolderName.trim()) &&
    (mode === 'blank' ? methodType !== 'ThermalDenaturation' || supportsOfflineThermal(model)
      : cloneReady);

  function chooseSource(row: WavelengthScanMethodSummary) {
    setSource(row);
    setCloneName(copyName(row.name));
    setCloneDescription(row.description ?? '');
  }

  return (
    <Dialog open fullWidth maxWidth="md" aria-labelledby="new-method-title" onClose={onClose}
      onSubmit={(event) => {
        event.preventDefault();
        if (!canSubmit) return;
        const target = stageFolder ? { newFolder: { name: newFolderName.trim(), parentFolderId: destination ?? null } }
          : hasFolders ? { folderId: destination ?? null } : {};
        const metadata = { name: submittedName, ...(description.trim() ? { description: description.trim() } : {}) };
        if (mode === 'clone' && source && cloneDraft) {
          onCreate({ ...metadata, ...target, ...cloneDraft,
            origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion } });
        } else if (mode === 'blank') {
          onCreate({ ...metadata, ...target, methodType, ...(model === nativeScanModel ? {} : { instrumentModel: model }) });
        }
      }}
      slotProps={{ paper: { component: 'form', sx: { height: 'min(590px, calc(100dvh - 48px))' } } }}>
      <DialogTitle id="new-method-heading-layout" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <NoteAddOutlinedIcon fontSize="small" color="primary" />
        <span id="new-method-title">{t('dialogs.newMethod.title')}</span>
        <IconButton size="small" aria-label={t('dialogs.newMethod.closeAria')} onClick={onClose} sx={{ ml: 'auto' }}><CloseOutlinedIcon fontSize="small" /></IconButton>
      </DialogTitle>
      <Box sx={{ px: 3, pb: 1.5 }}>
        <ToggleButtonGroup exclusive size="small" value={mode} aria-label={t('dialogs.newMethod.modeAria')}
          sx={{ '& .MuiToggleButton-root.Mui-selected': { color: 'primary.main', bgcolor: 'action.selected' } }}
          onChange={(_, value: typeof mode | null) => { if (value) setMode(value); }}>
          <ToggleButton value="blank">{t('dialogs.newMethod.modeBlank')}</ToggleButton>
          <ToggleButton value="clone">{t('dialogs.newMethod.modeClone')}</ToggleButton>
          <ToggleButton value="import">{t('dialogs.newMethod.modeImport')}</ToggleButton>
        </ToggleButtonGroup>
      </Box>
      {importing ? <DialogContent dividers>
        <Stack component="section" aria-labelledby="new-method-import-title" spacing={1.5} sx={{ maxWidth: 560 }}>
          <Typography id="new-method-import-title" variant="subtitle1" component="h2">{t('dialogs.newMethod.importTitle')}</Typography>
          <Typography variant="body2">{t('dialogs.newMethod.importFileType')}</Typography>
          <Typography variant="body2" color="text.secondary">
            {t('dialogs.newMethod.importDescription')}
          </Typography>
          <Alert role="status" id="new-method-import-unavailable" severity="info">
            {t('dialogs.newMethod.importUnavailable')}
          </Alert>
        </Stack>
      </DialogContent> : <DialogContent dividers sx={{ display: 'flex', gap: 2, overflow: 'hidden' }}>
        <Stack spacing={1.5} sx={{ flex: '0 0 46%', minWidth: 0, minHeight: 0 }}>
          {mode === 'blank' ? <>
            <Stack spacing={0.5}>
              <Typography id="new-method-model-label" variant="subtitle2">{t('dialogs.newMethod.modelLabel')}</Typography>
              <ToggleButtonGroup aria-labelledby="new-method-model-label" exclusive size="small" value={model}
                onChange={(_, selection: typeof model | null) => {
                  if (!selection) return;
                  setModel(selection);
                  if (methodType === 'ThermalDenaturation' && !supportsOfflineThermal(selection)) setMethodType('Scan');
                }}
                sx={{ '& .MuiToggleButton-root': { flex: 1, lineHeight: 1.3, px: 0.5 },
                  '& .MuiToggleButton-root.Mui-selected': { color: 'primary.main', bgcolor: 'action.selected' } }}>
                {scanModels.map(item => <ToggleButton key={item} value={item}>{item}</ToggleButton>)}
              </ToggleButtonGroup>
            </Stack>
            <FormControl>
              <FormLabel id="new-method-type-label">{t('dialogs.newMethod.typeLabel')}</FormLabel>
              <RadioGroup aria-labelledby="new-method-type-label" value={methodType}
                onChange={(_, value) => { if (value === 'Scan' || value === 'WavelengthProgram' || value === 'TimeDrive' || value === 'ScanningQuant' || value === 'WavelengthQuant' || (value === 'ThermalDenaturation' && supportsOfflineThermal(model))) setMethodType(value); }}
                sx={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 0.5, mt: 0.5 }}>
                {Object.entries(methodTypeLabels).map(([type, label]) => (
                  <FormControlLabel key={type} value={type} control={<Radio size="small" />} disabled={type !== 'Scan' && type !== 'WavelengthProgram' && type !== 'TimeDrive' && type !== 'ScanningQuant' && type !== 'WavelengthQuant' && (type !== 'ThermalDenaturation' || !supportsOfflineThermal(model))} label={label}
                    sx={{ m: 0, pr: 1, border: 1, borderColor: 'divider', borderRadius: 1,
                      ...(type === methodType && { bgcolor: 'action.selected', borderColor: 'primary.main', color: 'primary.main' }) }} />
                ))}
              </RadioGroup>
            </FormControl>
            {(methodType !== 'Scan' || model !== nativeScanModel) && <Typography variant="caption" color="text.secondary">
              {t('dialogs.newMethod.offlineCombinationNote', { type: methodTypeLabels[methodType] })}
            </Typography>}
            {!supportsOfflineThermal(model) && <Typography variant="caption" color="text.secondary">
              {t('dialogs.newMethod.noThermalNote', { model })}
            </Typography>}
          </> : <>
            <TextField label={t('dialogs.newMethod.searchSource')} size="small" value={sourceSearch}
              onChange={event => {
                if (event.target.value.trim() !== queryText) {
                  clonePageFocus.current = null;
                  setSourcePage(0);
                }
                setSourceSearch(event.target.value);
              }}
              onKeyDown={event => { if (event.key === 'Enter') event.preventDefault(); }} />
            {cloneList.isError && <Alert severity="error" action={<Button onClick={() => void cloneList.refetch()}>{t('common.retry')}</Button>}>{t('dialogs.newMethod.loadSourcesFailed')}</Alert>}
            <List ref={cloneSourcesRef} dense disablePadding aria-label={t('dialogs.newMethod.sourcesAria')} onKeyDown={moveCloneSourceFocus}
              sx={{ flex: 1, minHeight: 0, overflow: 'auto', border: 1, borderColor: 'divider' }}>
              {cloneList.data?.items.map(({ method, instrumentModel }) => {
                const unavailableReason = methodLibraryCloneUnavailableReason(method.methodType);
                const selected = method.methodId === source?.methodId;
                return <ListItemButton key={method.methodId} data-clone-source selected={selected} disabled={Boolean(unavailableReason)}
                  aria-pressed={selected} onClick={() => chooseSource(method)}>
                  <Box sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
                    <Typography variant="body2">{method.name}</Typography>
                    <Typography variant="caption" color="text.secondary">
                      {method.methodCode} · r{method.draftVersion} · {methodTypeLabel(method.methodType)} · {instrumentModel} · {folderPath(folders, method.folderId ?? null)}
                    </Typography>
                    {(unavailableReason || method.description) && <Typography variant="caption" color="text.secondary"
                      sx={{ display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden' }}>
                      {unavailableReason ?? method.description}
                    </Typography>}
                  </Box>
                </ListItemButton>;
              })}
              {cloneList.isSuccess && cloneList.data.items.length === 0 &&
                <Typography component="li" variant="body2" sx={{ p: 1 }}>{t('dialogs.newMethod.noMatchingSources')}</Typography>}
            </List>
            {(hasPagedSources || (lastSourcePage ?? 0) > 0 || cloneList.isFetching) &&
              <Stack component="nav" aria-label={t('dialogs.newMethod.paginationAria')} direction="row" spacing={1} sx={{ alignItems: 'center' }}>
                <Button size="small" type="button" aria-label={t('dialogs.newMethod.previousSources')} aria-disabled={sourcePage === 0 || cloneList.isFetching}
                  onClick={event => {
                    if (sourcePage === 0 || cloneList.isFetching) return;
                    clonePageFocus.current = event.detail === 0 ? event.currentTarget : null;
                    setSourcePage(sourcePage - 1);
                  }}>{t('common.previousPage')}</Button>
                <Typography variant="caption" aria-live="polite">
                  {sourceTotal === undefined || sourcePage > (lastSourcePage ?? 0) ? t('dialogs.newMethod.pageNumber', { page: sourcePage + 1 })
                    : sourceTotal === 0 ? "0 / 0"
                    : `${sourcePage * cloneSourcePageSize + 1}–${Math.min((sourcePage + 1) * cloneSourcePageSize, sourceTotal)} / ${sourceTotal}`}
                </Typography>
                <Button size="small" type="button" aria-label={t('dialogs.newMethod.nextSources')}
                  aria-disabled={lastSourcePage === undefined || sourcePage >= lastSourcePage || cloneList.isFetching}
                  onClick={event => {
                    if (lastSourcePage === undefined || sourcePage >= lastSourcePage || cloneList.isFetching) return;
                    clonePageFocus.current = event.detail === 0 ? event.currentTarget : null;
                    setHasPagedSources(true);
                    setSourcePage(sourcePage + 1);
                  }}>{t('common.nextPage')}</Button>
              </Stack>}
            {source && !cloneList.data?.items.some(({ method }) => method.methodId === source.methodId) &&
              <Typography variant="caption" sx={{ overflowWrap: 'anywhere' }}>{t('dialogs.newMethod.sourceOutsidePage', { name: source.name, version: source.draftVersion })}</Typography>}
            {needsThermalFields && <Alert severity="warning">{t('dialogs.newMethod.legacyThermalWarning')}</Alert>}
            {preparedSource && cloneDraft && !isCleanManualConcentration(cloneConfig?.sampleTemplate) &&
              <Alert severity="info">{t('dialogs.newMethod.preparedCloneHint')}</Alert>}
            {unavailableSource && <Alert severity="warning"
              action={<Button size="small" onClick={() => { setSource(undefined); void cloneList.refetch(); }}>{t('dialogs.newMethod.refreshSources')}</Button>}>
              {savedSource && !savedSource.archivedAtUtc && !persisted.isError
                ? methodLibraryCloneUnavailableReason(savedSource.configuration.methodType, savedSource, preparedCloneCapabilities) ??
                  t('dialogs.newMethod.sourceMissingConfig')
                : t('dialogs.newMethod.sourceUnavailable')}
            </Alert>}
          </>}
        </Stack>
        <Stack spacing={1} sx={{ flex: 1, minWidth: 0, minHeight: 0 }}>
          <TextField label={t('dialogs.newMethod.nameLabel')} name="name" autoFocus required={cloning} fullWidth size="small"
            value={name} placeholder={cloning ? undefined : suggestedName}
            onFocus={event => { if (!cloning && blankName === undefined) event.target.select(); }}
            onChange={event => (cloning ? setCloneName : setBlankName)(event.target.value)}
            slotProps={{ htmlInput: { maxLength: 200 } }} />
          <TextField label={t('dialogs.newMethod.descriptionLabel')} fullWidth size="small" multiline rows={2}
            value={description} onChange={event => (cloning ? setCloneDescription : setBlankDescription)(event.target.value)}
            slotProps={{ htmlInput: { maxLength: 1000 } }} />
          {hasFolders && <StagedMethodFolder enabled={stageFolder} name={newFolderName}
            disabled={!stageFolder && destination === undefined}
            onEnable={(enabled) => {
              // The displayed parent is confirmed by staging, even if it is the library root.
              if (enabled) {
                if (destination === undefined) return;
                setDestinationOverride(destination);
              }
              setStageFolder(enabled);
            }} onName={setNewFolderName} />}
          {hasFolders && renderFolderPicker({
            folders, destination, current: currentFolder, filter: destinationFilter, showPath,
            setFilter: (value) => { setDestinationFilter(value); setShowPath(false); },
            select: setDestinationOverride,
          })}
        </Stack>
      </DialogContent>}
      <DialogActions>
        {!importing && hasFolders && (stageFolder && newFolderName.trim() && destination !== undefined
          ? <Typography variant="body2" role="status" sx={{ flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}>
            {t('dialogs.newMethod.stagedSaveTo', { parent: folderPath(folders, destination), folder: newFolderName.trim() })}
          </Typography>
          : renderFolderDestination(folders, destination, t('dialogs.newMethod.saveTo'), showPath, () => setShowPath(!showPath)))}
        <Button onClick={onClose}>{t('common.cancel')}</Button>
        <Button variant="contained" type={importing ? 'button' : 'submit'} disabled={!canSubmit}
          aria-describedby={importing ? 'new-method-import-unavailable' : undefined}>
          {importing ? t('dialogs.newMethod.submitImport') : mode === 'clone' ? t('dialogs.newMethod.submitClone') : t('dialogs.newMethod.submitCreate')}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

function moveCloneSourceFocus(event: KeyboardEvent<HTMLElement>) {
  const { key, ctrlKey, altKey, metaKey, shiftKey, target, currentTarget } = event;
  if (event.defaultPrevented || ctrlKey || altKey || metaKey || shiftKey ||
      (key !== 'ArrowUp' && key !== 'ArrowDown' && key !== 'Home' && key !== 'End')) return;

  const sources = Array.from(currentTarget.querySelectorAll<HTMLElement>(
    '[data-clone-source]:not([aria-disabled="true"]):not(:disabled)',
  ));
  const index = sources.findIndex(button => button === target);
  if (index < 0) return;

  event.preventDefault();
  const next = key === 'Home' ? 0 : key === 'End' ? sources.length - 1 : index + (key === 'ArrowUp' ? -1 : 1);
  // Moving focus never activates the source button or changes the pending clone.
  sources[next]?.focus();
}

function copyName(name: string) { return `${name.slice(0, 195)}_Copy`.slice(0, 200); }
