import { useId, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  Alert, Box, Button, Checkbox, Chip, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle,
  IconButton, MenuItem, Stack, Tab, Tabs, TextField, Typography,
} from '@mui/material';
import ArrowDownwardIcon from '@mui/icons-material/ArrowDownward';
import ArrowUpwardIcon from '@mui/icons-material/ArrowUpward';
import DragIndicatorIcon from '@mui/icons-material/DragIndicator';
import LockOutlinedIcon from '@mui/icons-material/LockOutlined';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { MethodSampleGrid } from './MethodSampleGrid';
import { samplePasteColumns, type PasteColumn } from './methodSamplePaste';
import { canConfigureSampleReplicates, dissolvedSolidUnit, isDerivedPreparation, isQuant, planSampleReplicates, samplePreparationLabels, type EffectiveSampleConcentrations, type SamplePreparationMode, type SampleTemplate } from './methodSampleTemplate';
import type { SamplerLayout } from './methodAutoSampler';
import { configurableSampleColumn, displaySampleNumber, projectSampleColumns, requiredDisplayColumn,
  type SampleColumnDisplay, type SampleTableDisplay } from './sampleTableDisplay';

const NUMBER_FORMAT_EXAMPLE = '123.45678';
const COLUMN_DRAG_MIME = 'application/x-flow-pilot-format-column';

type PrecisionMode = 'Automatic' | 'DecimalPlaces' | 'SignificantFigures';
type DraftColumn = { columnId: string; hidden: boolean; mode: PrecisionMode; digits: string };

function initialize(columns: readonly PasteColumn[], value?: SampleTableDisplay | null): DraftColumn[] {
  const byId = new Map(value?.columns.map((item) => [item.columnId, item]));
  return projectSampleColumns(columns, value, true).filter(configurableSampleColumn).map((column) => {
    const pref = byId.get(column.id);
    const mode = pref?.precisionMode === 'DecimalPlaces' || pref?.precisionMode === 'SignificantFigures' ? pref.precisionMode : 'Automatic';
    return { columnId: column.id, hidden: pref?.hidden ?? false, mode, digits: pref?.digits?.toString() ?? '3' };
  });
}

function invalidDigits(item: DraftColumn) {
  return item.mode !== 'Automatic' && (!/^[0-9]$/u.test(item.digits) || (item.mode === 'SignificantFigures' && item.digits === '0'));
}

function preference(column: DraftColumn): SampleColumnDisplay {
  return {
    columnId: column.columnId,
    ...(column.hidden ? { hidden: true } : {}),
    ...(column.mode === 'Automatic' || invalidDigits(column) ? {} : { precisionMode: column.mode, digits: Number(column.digits) }),
  };
}

function isPending(initial: DraftColumn[], draft: DraftColumn[]) {
  return JSON.stringify(initial.map(preference)) !== JSON.stringify(draft.map(preference)) || draft.some(invalidDigits);
}

type Props = {
  active: boolean;
  initialColumnId?: string;
  methodName: string;
  methodType: string;
  template: SampleTemplate;
  sipper?: boolean;
  autoSampler?: SamplerLayout;
  targetTemperature?: number | null;
  cellSlots?: readonly number[];
  preparation?: { concentrationUnit: string; supportsDilution?: boolean; effective?: EffectiveSampleConcentrations };
  onClose: () => void;
} & (
  | { frozenRevision: number; stale?: never; notice?: never; onDirty?: never; onApply?: never }
  | { frozenRevision?: never; stale: boolean; notice?: string;
      onDirty: (dirty: boolean) => void; onApply: (value?: SampleTableDisplay, preparationMode?: SamplePreparationMode, replicates?: number) => void }
);

export function MethodSampleDisplayWorkspace({
  active, stale, notice, frozenRevision, methodName, methodType, template, sipper, autoSampler, targetTemperature, cellSlots, preparation, initialColumnId,
  onDirty, onApply, onClose,
}: Props) {
  const { t } = useTranslation('methods');
  const readOnly = frozenRevision !== undefined;
  const quantified = isQuant(methodType);
  const factorVisible = !quantified && methodType !== 'TimeDrive';
  const columns = samplePasteColumns(template, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper);
  const [initial] = useState(() => initialize(columns, template.display));
  const [draft, setDraft] = useState(initial);
  const [selected, setSelected] = useState(() => initial.find(({ columnId }) => columnId === initialColumnId)?.columnId
    ?? initial[0]?.columnId ?? '');
  const canChooseReplicates = !readOnly && !preparation && canConfigureSampleReplicates(template, methodType);
  const showReplicates = canChooseReplicates || template.replicatesPerSample != null;
  const hasSettings = !!preparation || showReplicates;
  const [pane, setPane] = useState<'settings' | 'columns'>(() =>
    hasSettings && !readOnly && !initialColumnId ? 'settings' : 'columns');
  const activePane = hasSettings ? pane : 'columns';
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [confirmResize, setConfirmResize] = useState(false);
  const [initialReplicates] = useState(() => template.replicatesPerSample?.toString() ?? '');
  const [replicates, setReplicates] = useState(initialReplicates);
  const replicatesChanged = canChooseReplicates && initialReplicates !== replicates;
  const replicatePlan = useMemo(() => replicatesChanged && /^[1-9]$/u.test(replicates)
    ? planSampleReplicates(template, Number(replicates), methodType) : null,
  [replicatesChanged, replicates, template, methodType]);
  const replicatePreview = useMemo(() => replicatePlan?.apply(), [replicatePlan]);
  const previewTemplate = replicatePreview ?? template;
  const replicateError = replicatesChanged && !replicatePreview;
  const replicateErrorText = !/^[1-9]$/u.test(replicates)
    ? t('sampleDisplay.invalidReplicateInt')
    : t('sampleDisplay.cannotResizeTemplate');
  const draggedColumn = useRef<string>(undefined);
  const [dropColumn, setDropColumn] = useState<string>();
  const current = draft.find((item) => item.columnId === selected);
  const definition = columns.find((item) => item.id === selected);
  const definitions = new Map(columns.map((item) => [item.id, item]));
  const display: SampleTableDisplay = { columns: draft.map(preference) };
  const [initialMode] = useState<SamplePreparationMode>(() => {
    if (template.preparationMode === 'DissolvedSolid' || template.preparationMode === 'DissolvedAndDilution') return template.preparationMode;
    return 'Concentration';
  });
  const [draftMode, setDraftMode] = useState(initialMode);
  const modeChanged = !!preparation && draftMode !== initialMode;
  const unsupportedUnit = preparation?.concentrationUnit !== dissolvedSolidUnit;
  const cannotChoosePreparation = (mode: SamplePreparationMode) =>
    (isDerivedPreparation(mode) && unsupportedUnit) || (mode === 'DissolvedAndDilution' && !preparation?.supportsDilution);
  const formatDirty = isPending(initial, draft);
  const dirty = !readOnly && (formatDirty || modeChanged || replicatesChanged);
  const invalid = readOnly ? undefined : draft.find(invalidDigits);
  const slot = current ? draft.indexOf(current) : -1;
  // Preserve a legacy order for this edit session. New and already aligned layouts
  // keep the reference's two identity anchors without reordering a saved method.
  const firstMovableSlot = initial[0]?.columnId === 'sampleId' && initial[1]?.columnId === 'type' ? 2 : 0;
  const titleId = useId();
  const discardTitleId = useId();
  const resizeTitleId = useId();
  const paneId = useId();
  const titleRef = useRef<HTMLElement>(null);
  const workspaceRef = useRef<HTMLDivElement>(null);
  const lastFocusedRef = useRef<HTMLElement | null>(null);
  const selectedRowRef = useRef<HTMLLIElement>(null);
  const digitsRef = useRef<HTMLInputElement>(null);
  const focusDigits = useRef(false);
  const replicateRef = useRef<HTMLInputElement>(null);
  const focusReplicates = useRef(false);

  const dialogOpen = confirmDiscard || confirmResize;
  const dialogOpenRef = useRef(dialogOpen);
  useLayoutEffect(() => {
    dialogOpenRef.current = dialogOpen;
  }, [dialogOpen]);
  const prevActiveRef = useRef(false);

  useLayoutEffect(() => {
    const wasActive = prevActiveRef.current;
    prevActiveRef.current = active;
    if (active && !wasActive && !dialogOpenRef.current) {
      const remembered = lastFocusedRef.current;
      if (
        remembered &&
        remembered.isConnected &&
        workspaceRef.current?.contains(remembered) &&
        !remembered.closest('[hidden]') &&
        !remembered.matches(':disabled') &&
        remembered.getAttribute('aria-disabled') !== 'true'
      ) {
        remembered.focus();
      } else {
        titleRef.current?.focus();
      }
    }
    return () => {
      // React Activity hides subtrees by running layout cleanup without unmounting.
      prevActiveRef.current = false;
    };
  }, [active]);
  useLayoutEffect(() => {
    setDropColumn(undefined);
    // Workbench Activity disconnects effects when hidden, and an interrupted
    // native drag is not guaranteed to dispatch dragend.
    return () => { draggedColumn.current = undefined; };
  }, [active, stale, readOnly]);
  useLayoutEffect(() => {
    if (active && activePane === 'columns')
      selectedRowRef.current?.scrollIntoView?.({ block: 'nearest' });
  }, [active, activePane, selected, slot]);
  useLayoutEffect(() => {
    if (focusDigits.current && active && activePane === 'columns' && digitsRef.current) {
      focusDigits.current = false;
      digitsRef.current.focus();
    }
  }, [selected, active, activePane]);

  useLayoutEffect(() => {
    if (focusReplicates.current && active && activePane === 'settings') {
      focusReplicates.current = false;
      replicateRef.current?.focus();
    }
  }, [active, activePane]);

  function inspectColumn(id: string) {
    if (hasSettings) setPane('columns');
    setSelected(id);
  }

  function stage(next: DraftColumn[]) {
    if (!onDirty || stale) return;
    onDirty(isPending(initial, next) || modeChanged || replicatesChanged);
    setDraft(next);
  }
  function stagePreparation(next: SamplePreparationMode) {
    if (!onDirty || !preparation || stale || cannotChoosePreparation(next)) return;
    onDirty(formatDirty || next !== initialMode || replicatesChanged);
    setDraftMode(next);
  }
  function change(update: Partial<DraftColumn>, id = selected) {
    stage(draft.map((item) => item.columnId === id ? { ...item, ...update } : item));
  }
  function canMove(from: number, to: number) {
    return !readOnly && !stale && from !== to && from >= firstMovableSlot && from < draft.length &&
      to >= firstMovableSlot && to < draft.length;
  }

  function move(from: number, to: number) {
    if (!canMove(from, to)) return;
    const next = [...draft];
    const moved = next.splice(from, 1)[0]!;
    next.splice(to, 0, moved);
    stage(next);
    setSelected(moved.columnId);
  }

  function endColumnDrag() {
    draggedColumn.current = undefined;
    setDropColumn(undefined);
  }
  function stageReplicates(next: string) {
    if (!onDirty || !canChooseReplicates || stale) return;
    onDirty(formatDirty || modeChanged || next !== initialReplicates);
    setReplicates(next);
  }
  const blocked = !dirty || !!invalid || stale || (modeChanged && cannotChoosePreparation(draftMode)) ||
    replicateError;
  function apply(confirmed = false) {
    if (!onApply || blocked) return;
    if (!confirmed && replicatePlan?.removed) { setConfirmResize(true); return; }
    setConfirmResize(false);
    const currentDisplay = formatDirty ? display : undefined;
    const currentPreparation = modeChanged ? draftMode : undefined;
    if (replicatePlan) onApply(currentDisplay, currentPreparation, Number(replicates));
    else if (modeChanged) onApply(currentDisplay, currentPreparation);
    else onApply(display);
  }
  function close() {
    if (dirty) setConfirmDiscard(true);
    else onClose();
  }

  return <Box ref={workspaceRef} className="wb-workspace" sx={{ height: '100%' }} data-document-shortcuts="local" aria-labelledby={titleId}
    onFocusCapture={(event) => {
      if (event.target instanceof HTMLElement && event.currentTarget.contains(event.target)) {
        lastFocusedRef.current = event.target;
      }
    }}
    onKeyDown={(event) => {
      if (
        !active ||
        event.key !== 'Escape' ||
        event.defaultPrevented ||
        event.nativeEvent.isComposing ||
        event.altKey || event.ctrlKey || event.metaKey || event.shiftKey ||
        confirmDiscard || confirmResize ||
        !(event.target instanceof Node) ||
        !event.currentTarget.contains(event.target)
      ) return;
      if (
        event.target instanceof Element &&
        event.target.closest('[role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"], [aria-expanded="true"]')
      ) return;
      event.preventDefault();
      event.stopPropagation();
      close();
    }}>
    <header className="wb-workspace-heading">
      <div>
        <Box component="h1" id={titleId} tabIndex={-1} ref={titleRef} sx={{ outline: 'none' }}>
          {t('sampleDisplay.title')}
          {readOnly && <Chip size="small" variant="outlined" label={t('sampleDisplay.readOnlyBadge', { revision: frozenRevision })} />}
        </Box>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{methodName}</Typography>
      </div>
      <div className="wb-command-bar">
        <Button variant="outlined" onClick={close}>{readOnly ? t('common.close') : t('common.cancel')}</Button>
        {onApply && <Button variant="contained" disabled={blocked} onClick={() => apply()}>{t('sampleDisplay.apply')}</Button>}
      </div>
    </header>
    <Stack spacing={0.75} sx={{ px: 'var(--wb-inset)', py: 1, borderBottom: '1px solid var(--wb-rule)' }}>
      <Typography variant="body2" color="text.secondary">
        {readOnly
          ? t('sampleDisplay.readOnlyHint')
          : preparation
            ? t('sampleDisplay.preparationHint')
            : canChooseReplicates
              ? t('sampleDisplay.replicatesHint')
              : t('sampleDisplay.displayOnlyHint')}
      </Typography>
      {stale && <Alert severity="warning">{t('sampleDisplay.staleWarning')}</Alert>}
      {notice && <Alert severity="info">{notice}</Alert>}
    </Stack>
    <Box sx={{ flex: 1, minHeight: 0 }}>
      <Group orientation="horizontal">
        <Panel minSize="35%">
          <Stack sx={{ height: '100%', minHeight: 0, p: 'var(--wb-inset)' }} spacing={1}>
            <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'baseline', gap: 1 }}>
              <Typography variant="h2">{t('sampleDisplay.tablePreview')}</Typography>
              <Typography variant="body2" color="text.secondary" role="status">{t('sampleDisplay.rowCount', { count: previewTemplate.rows.length })}</Typography>
            </Stack>
            <Box sx={{ flex: 1, minHeight: 0 }}>
            <MethodSampleGrid template={readOnly ? template : { ...previewTemplate, display, preparationMode: modeChanged ? draftMode : template.preparationMode }}
              effectiveConcentrations={modeChanged ? undefined : preparation?.effective}
              quantified={quantified} factorVisible={factorVisible}
              autoSampler={autoSampler} targetTemperature={targetTemperature} cellSlots={cellSlots} sipper={sipper}
              fieldErrors={{}} previewSelectedColumn={activePane === 'columns' ? selected : ''}
              onInspectColumn={(id) => { if (draft.some((item) => item.columnId === id)) inspectColumn(id); }} />
            </Box>
          </Stack>
        </Panel>
        <Separator className="wb-splitter" aria-label={t('sampleDisplay.splitterLabel')} />
        <Panel defaultSize="320px" minSize="240px" maxSize="480px">
          <Stack spacing={1} component="aside" aria-label={hasSettings ? t('sampleDisplay.formatSettingsLabel') : t('sampleDisplay.columnSettingsLabel')}
            sx={{ p: 'var(--wb-inset)', height: '100%', overflow: 'auto', bgcolor: 'var(--wb-surface)' }}>
            {hasSettings && <Tabs value={activePane} variant="fullWidth"
              sx={{ minHeight: 'var(--wb-panel-header)', '& .MuiTab-root': { minHeight: 'var(--wb-panel-header)', py: 0 } }}
              onChange={(_, next: 'settings' | 'columns') => {
              if (next === 'settings') endColumnDrag();
              setPane(next);
            }} aria-label={t('sampleDisplay.formatTabsLabel')}>
              <Tab value="settings" label={t('sampleDisplay.settingsTab')} id={paneId + '-settings-tab'} aria-controls={paneId + '-settings'} />
              <Tab value="columns" label={t('sampleDisplay.columnsTab')} id={paneId + '-columns-tab'} aria-controls={paneId + '-columns'} />
            </Tabs>}
            {invalid && <Alert severity="error" icon={false} action={<Button size="small" color="inherit" onClick={() => {
              if (selected === invalid.columnId && activePane === 'columns') digitsRef.current?.focus();
              else { focusDigits.current = true; inspectColumn(invalid.columnId); }
            }}>{t('sampleDisplay.locateDigits')}</Button>}>
              {t('sampleDisplay.invalidDigitsAlert', { column: definitions.get(invalid.columnId)?.title ?? t('sampleDisplay.defaultColumnName') })}
            </Alert>}
            {replicateError && activePane === 'columns' && <Alert severity="error"
              action={<Button size="small" color="inherit" disabled={stale} onClick={() => {
                endColumnDrag();
                focusReplicates.current = true;
                setPane('settings');
              }}>{t('sampleDisplay.locateReplicates')}</Button>}>{replicateErrorText}</Alert>}
            {hasSettings && <Box role="tabpanel" id={paneId + '-settings'} aria-labelledby={paneId + '-settings-tab'}
              hidden={activePane !== 'settings'}>
              <Stack spacing={1.25}>
                {showReplicates && <>
                  <Typography variant="h2">{t('sampleDisplay.sampleDesignTitle')}</Typography>
                  <TextField label={t('sampleDisplay.replicatesLabel')} size="small" inputRef={replicateRef}
                    placeholder={t('sampleDisplay.replicatesPlaceholder')} value={replicates} disabled={stale || !canChooseReplicates}
                    onChange={event => stageReplicates(event.target.value)}
                    error={replicateError}
                    helperText={!canChooseReplicates ? t(readOnly ? 'sampleDisplay.replicatesReadOnlyHelper' : 'sampleDisplay.replicatesUnsupportedHelper')
                      : replicateError ? replicateErrorText : replicatePlan
                        ? t('sampleDisplay.replicatesPlanHelper', { added: replicatePlan.added, removed: replicatePlan.removed })
                        : t('sampleDisplay.replicatesDefaultHelper')}
                    slotProps={{ htmlInput: { inputMode: 'numeric' } }} />
                </>}
                {preparation && <>
              <Typography variant="h2">{t('sampleDisplay.preparationTitle')}</Typography>
              <TextField select label={t('sampleDisplay.preparationModeLabel')} size="small" value={draftMode} disabled={stale}
                onChange={event => stagePreparation(event.target.value as SamplePreparationMode)}
                helperText={unsupportedUnit
                  ? t('sampleDisplay.preparationUnitWarning')
                  : draftMode === 'DissolvedAndDilution'
                    ? t('sampleDisplay.preparationDilutionHelper')
                    : draftMode === 'DissolvedSolid'
                      ? t('sampleDisplay.preparationDissolvedHelper')
                      : t('sampleDisplay.preparationManualHelper')}>
                <MenuItem value="Concentration">{samplePreparationLabels.Concentration}</MenuItem>
                <MenuItem value="DissolvedSolid" disabled={unsupportedUnit}>{samplePreparationLabels.DissolvedSolid}</MenuItem>
                {preparation.supportsDilution && <MenuItem value="DissolvedAndDilution" disabled={unsupportedUnit}>
                  {samplePreparationLabels.DissolvedAndDilution}
                </MenuItem>}
              </TextField>
                </>}
              </Stack>
            </Box>}
            <Box role={hasSettings ? 'tabpanel' : undefined} id={hasSettings ? paneId + '-columns' : undefined}
              aria-labelledby={hasSettings ? paneId + '-columns-tab' : undefined} hidden={activePane !== 'columns'}>
            <Stack spacing={1}>
            <Stack direction="row" role="group" aria-label={t('sampleDisplay.columnActionsLabel')} spacing={0.5}>
              <IconButton aria-label={t('sampleDisplay.moveColumnUp')} title={t('sampleDisplay.moveColumnUp')} disabled={!canMove(slot, slot - 1)} onClick={() => move(slot, slot - 1)}>
                <ArrowUpwardIcon sx={{ fontSize: 'var(--wb-toolbar-icon)' }} />
              </IconButton>
              <IconButton aria-label={t('sampleDisplay.moveColumnDown')} title={t('sampleDisplay.moveColumnDown')} disabled={!canMove(slot, slot + 1)} onClick={() => move(slot, slot + 1)}>
                <ArrowDownwardIcon sx={{ fontSize: 'var(--wb-toolbar-icon)' }} />
              </IconButton>
            </Stack>
            <Box component="ol" aria-label={t('sampleDisplay.columnOrderLabel')} sx={{
              maxHeight: 'calc(8 * var(--wb-control, 30px) + 2px)', overflow: 'auto', listStyle: 'none',
              m: 0, p: 0, border: '1px solid var(--wb-rule)',
            }}>
              {draft.map(({ columnId, hidden }, index) => {
                const movable = !readOnly && !stale && index >= firstMovableSlot;
                const column = definitions.get(columnId);
                const columnTitle = column?.title ?? columnId;
                const required = !!column && requiredDisplayColumn(column);
                const dragSource = () => draft.findIndex((item) => item.columnId === draggedColumn.current);
                return <Stack component="li" key={columnId} data-format-column={columnId}
                  ref={columnId === selected ? selectedRowRef : undefined} direction="row" spacing={0.5}
                  onDragOver={(event) => {
                    if (!active || !canMove(dragSource(), index) || !event.dataTransfer.types.includes(COLUMN_DRAG_MIME)) return;
                    event.preventDefault();
                    event.dataTransfer.dropEffect = 'move';
                    setDropColumn(columnId);
                  }}
                  onDragLeave={(event) => {
                    if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget))
                      setDropColumn((current) => current === columnId ? undefined : current);
                  }}
                  onDrop={(event) => {
                    if (!active || !canMove(dragSource(), index) ||
                        event.dataTransfer.getData(COLUMN_DRAG_MIME) !== draggedColumn.current) return;
                    event.preventDefault();
                    move(dragSource(), index);
                    endColumnDrag();
                  }}
                  sx={{ px: 0.5, minHeight: 'var(--wb-control, 30px)', alignItems: 'center', overflowWrap: 'anywhere',
                    bgcolor: columnId === selected ? 'action.selected' : undefined,
                    boxShadow: columnId === dropColumn ? 'inset 0 0 0 1px var(--wb-accent)' : undefined }}>
                  <Box component="span" aria-hidden="true" sx={{ minWidth: 18, display: 'flex' }}>
                    {movable ? <Box component="span" draggable title={t('sampleDisplay.dragColumnTitle')} sx={{ display: 'flex', cursor: 'grab' }}
                      onDragStart={(event) => {
                        if (!active || !movable) { event.preventDefault(); return; }
                        draggedColumn.current = columnId;
                        event.dataTransfer.effectAllowed = 'move';
                        event.dataTransfer.setData(COLUMN_DRAG_MIME, columnId);
                      }} onDragEnd={endColumnDrag}>
                      <DragIndicatorIcon sx={{ fontSize: 'var(--wb-toolbar-icon)', color: 'text.secondary' }} />
                    </Box> : <LockOutlinedIcon sx={{ fontSize: 'var(--wb-toolbar-icon)', color: 'text.secondary' }} />}
                  </Box>
                  <Checkbox size="small" checked={!hidden}
                    disabled={!active || readOnly || stale || !column || required}
                    title={required ? t('sampleDisplay.requiredCannotHide') : undefined}
                    slotProps={{ input: { 'aria-label': t('sampleDisplay.showColumn', { column: columnTitle }),
                      'aria-description': required ? t('sampleDisplay.requiredCannotHide') : undefined } }}
                    onChange={(_, visible) => change({ hidden: !visible }, columnId)} sx={{ px: 0.5, py: 0.25 }} />
                  <Button type="button" size="small" variant="text" color={columnId === selected ? 'primary' : 'inherit'}
                    aria-pressed={columnId === selected} aria-description={required ? t('sampleDisplay.requiredCannotHide') : undefined}
                    disabled={!active || stale} onClick={() => setSelected(columnId)}
                    sx={{ flex: 1, minWidth: 0, minHeight: 24, p: 0, justifyContent: 'flex-start', textAlign: 'left',
                      typography: 'body2', textTransform: 'none',
                      '&.Mui-focusVisible': { outline: '2px solid var(--wb-accent)', outlineOffset: -2 } }}>
                    {columnTitle}{hidden ? t('sampleDisplay.hiddenSuffix') : ''}
                  </Button>
                  {required && <Typography aria-hidden="true" variant="caption" color="text.secondary"
                    sx={{ flexShrink: 0, pr: 0.5 }}>{t('common.required')}</Typography>}
                </Stack>;
              })}
            </Box>
            {current && definition && <Stack component="section" aria-labelledby={paneId + '-properties'}
              sx={{ gap: 'var(--wb-form-gap)' }}>
              <Stack direction="row" spacing={1} sx={{ alignItems: 'baseline', justifyContent: 'space-between' }}>
                <Typography variant="h3" id={paneId + '-properties'} sx={{ flexShrink: 0 }}>{t('sampleDisplay.columnProperties')}</Typography>
                <Typography variant="body2" color="text.secondary" sx={{ overflowWrap: 'anywhere', textAlign: 'end' }}>
                  {definition.title}{definition.unit && ` (${definition.unit})`}
                </Typography>
              </Stack>
              {definition.numeric && <>
                <TextField select label={t('sampleDisplay.numberFormat')} size="small" value={current.mode} disabled={readOnly || stale}
                  onChange={(event) => change({ mode: event.target.value as PrecisionMode, digits: '3' })}>
                  <MenuItem value="Automatic">{t('sampleDisplay.formatAuto')}</MenuItem>
                  <MenuItem value="DecimalPlaces">{t('sampleDisplay.formatDecimalPlaces')}</MenuItem>
                  <MenuItem value="SignificantFigures">{t('sampleDisplay.formatSignificantFigures')}</MenuItem>
                </TextField>
                {current.mode !== 'Automatic' && <TextField size="small" inputRef={digitsRef}
                  label={current.mode === 'DecimalPlaces' ? t('sampleDisplay.formatDecimalPlaces') : t('sampleDisplay.formatSignificantFigures')} value={current.digits} disabled={readOnly || stale}
                  onChange={(event) => change({ digits: event.target.value })} error={invalidDigits(current)}
                  helperText={t(current.mode === 'DecimalPlaces' ? 'sampleDisplay.digitsAllowed09' : 'sampleDisplay.digitsAllowed19')}
                  slotProps={{ htmlInput: { inputMode: 'numeric' } }} />}
                <TextField size="small" label={t('sampleDisplay.formatExample')}
                  value={invalidDigits(current) ? '—' : displaySampleNumber(NUMBER_FORMAT_EXAMPLE, preference(current))}
                  helperText={t('sampleDisplay.formatExampleHelper', { example: NUMBER_FORMAT_EXAMPLE })}
                  slotProps={{ input: { readOnly: true } }} />
              </>}
            </Stack>}
            </Stack>
            </Box>
          </Stack>
        </Panel>
      </Group>
    </Box>
    <Dialog open={active && confirmResize} onClose={() => setConfirmResize(false)} aria-labelledby={resizeTitleId}>
      <DialogTitle id={resizeTitleId}>{t('sampleDisplay.confirmResizeTitle')}</DialogTitle>
      <DialogContent><DialogContentText>{t('sampleDisplay.confirmResizeBody', { count: replicatePlan?.removed ?? 0 })}</DialogContentText></DialogContent>
      <DialogActions>
        <Button autoFocus onClick={() => setConfirmResize(false)}>{t('common.back')}</Button>
        <Button variant="contained" color="error" disabled={blocked} onClick={() => apply(true)}>{t('sampleDisplay.confirmApply')}</Button>
      </DialogActions>
    </Dialog>
    <Dialog open={active && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId}>
      <DialogTitle id={discardTitleId}>{t('sampleDisplay.confirmDiscardTitle')}</DialogTitle>
      <DialogActions>
        <Button onClick={() => setConfirmDiscard(false)}>{t('sampleDisplay.keepEditing')}</Button>
        <Button variant="outlined" color="error" onClick={onClose}>{t('sampleDisplay.discardChanges')}</Button>
      </DialogActions>
    </Dialog>
  </Box>;
}
