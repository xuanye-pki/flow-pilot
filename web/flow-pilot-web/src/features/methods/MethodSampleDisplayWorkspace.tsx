import { useId, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  Alert, Box, Button, ButtonBase, Checkbox, Chip, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle,
  FormControlLabel, IconButton, Menu, MenuItem, Stack, Tab, Tabs, Typography,
} from '@mui/material';
import ArrowDownwardIcon from '@mui/icons-material/ArrowDownward';
import ArrowUpwardIcon from '@mui/icons-material/ArrowUpward';
import DragIndicatorIcon from '@mui/icons-material/DragIndicator';
import LockOutlinedIcon from '@mui/icons-material/LockOutlined';
import { ChevronDown, ChevronRight, Plus, Star, Trash2 } from 'lucide-react';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { FormInput, FormNumberInput, FormSelect } from '../../shared/ui/form';
import { MethodSampleGrid } from './MethodSampleGrid';
import { samplePasteColumns, type PasteColumn } from './methodSamplePaste';
import {
  arrangeSampleRows,
  canConfigureSampleReplicates,
  effectiveSamplePreparationMode,
  sampleFactorVisible,
  defaultVolumeKeys,
  dissolvedSolidUnit,
  isDerivedPreparation,
  isQuant,
  nextSampleId,
  nonQuantPreparationLabels,
  nonQuantPreparationOptions,
  planSampleReplicates,
  samplePreparationLabels,
  type EffectiveSampleConcentrations,
  type NonQuantPreparationMode,
  type SampleColumn,
  type SampleDefaultVolumeKey,
  type SampleDefaultVolumes,
  type SampleDesignMode,
  type SamplePreparationMode,
  type SampleRow,
  type SampleSequenceOrder,
  type SampleTableFormatSettings,
  type SampleTemplate,
} from './methodSampleTemplate';
import type { SamplerLayout } from './methodAutoSampler';
import {
  configurableSampleColumn,
  displaySampleNumber,
  projectSampleColumns,
  requiredDisplayColumn,
  type SampleColumnDisplay,
  type SampleTableDisplay,
} from './sampleTableDisplay';

const NUMBER_FORMAT_EXAMPLE = '123.45678';
const COLUMN_DRAG_MIME = 'application/x-flow-pilot-format-column';
const FAVORITES_STORAGE_KEY = 'sample-column-favorites';
const MAX_VOLUME_ML = 999999.99;

type PrecisionMode = 'Automatic' | 'DecimalPlaces' | 'SignificantFigures';
type DraftColumn = { columnId: string; hidden: boolean; mode: PrecisionMode; digits: string };

type NormalizedFormatSettings = {
  autoId: boolean;
  sampleIdPrefix: string;
  designMode: SampleDesignMode;
  sequenceOrder: SampleSequenceOrder;
  controlAtStart: boolean;
  controlEveryRows: string;
  controlAtEnd: boolean;
  defaultVolumes: Partial<Record<SampleDefaultVolumeKey, string>>;
  requireComplete: boolean;
};

type FavoriteColumn = {
  name: string;
  kind: 'DataEntry' | 'TextSelection';
  fieldType: 'Text' | 'Number' | 'Enum';
  unit: string | null;
  required: boolean;
  choices: string[];
  dataProtection?: boolean;
};

type TemplateApplyPatch = {
  columns?: SampleColumn[];
  rows?: SampleRow[];
  formatSettings?: SampleTableFormatSettings;
  preparationMode?: string;
};

function readFavoriteColumns(): FavoriteColumn[] {
  try {
    const raw = localStorage.getItem(FAVORITES_STORAGE_KEY);
    if (!raw) return [];
    const parsed: unknown = JSON.parse(raw);
    if (!Array.isArray(parsed)) return [];
    const valid: FavoriteColumn[] = [];
    for (const item of parsed) {
      if (!item || typeof item !== 'object') continue;
      const obj = item as Record<string, unknown>;
      const name = typeof obj.name === 'string' ? obj.name.trim() : '';
      if (!name) continue;
      const kind = obj.kind === 'TextSelection' ? 'TextSelection'
        : obj.kind === 'DataEntry' ? 'DataEntry'
          : null;
      if (!kind) continue;
      const choices = Array.isArray(obj.choices)
        ? obj.choices.filter((c): c is string => typeof c === 'string' && c.trim().length > 0).map((c) => c.trim())
        : [];
      if (kind === 'TextSelection' && choices.length === 0) continue;
      const fieldType: FavoriteColumn['fieldType'] = kind === 'TextSelection'
        ? 'Enum'
        : (obj.fieldType === 'Number' || obj.numeric === true) ? 'Number' : 'Text';
      const unit = typeof obj.unit === 'string' && obj.unit.trim() ? obj.unit.trim() : null;
      const dataProtection = Boolean(obj.dataProtection ?? obj.protected ?? obj.isDataProtection);
      valid.push({
        name,
        kind,
        fieldType,
        unit,
        required: Boolean(obj.required),
        choices: kind === 'TextSelection' ? [...new Set(choices)] : [],
        ...(dataProtection ? { dataProtection: true } : {}),
      });
    }
    return valid;
  } catch {
    return [];
  }
}

function normalizeInitialFormatSettings(settings?: SampleTableFormatSettings | null): NormalizedFormatSettings {
  const volumes: Partial<Record<SampleDefaultVolumeKey, string>> = {};
  if (settings?.defaultVolumes) {
    for (const key of ['preparationVolumeMl', 'aliquotVolumeMl', 'finalVolumeMl', 'startingVolumeMl', 'addedVolumeMl'] as const) {
      const value = settings.defaultVolumes[key];
      if (value != null && Number.isFinite(value)) volumes[key] = String(value);
    }
  }
  return {
    autoId: settings?.autoId ?? true,
    sampleIdPrefix: settings?.sampleIdPrefix ?? 'Sample_',
    designMode: settings?.designMode === 'Measurements' ? 'Measurements' : 'Replicates',
    sequenceOrder: settings?.sequenceOrder === 'ByReplicate' ? 'ByReplicate' : 'BySample',
    controlAtStart: settings?.controlAtStart ?? false,
    controlEveryRows: settings?.controlEveryRows != null ? String(settings.controlEveryRows) : '',
    controlAtEnd: settings?.controlAtEnd ?? false,
    defaultVolumes: volumes,
    requireComplete: settings?.requireComplete ?? false,
  };
}

function serializeVolumes(
  draft: Partial<Record<SampleDefaultVolumeKey, string>>,
  allowedKeys: readonly SampleDefaultVolumeKey[],
): SampleDefaultVolumes | null {
  const result: SampleDefaultVolumes = {};
  let hasAny = false;
  for (const key of allowedKeys) {
    const raw = draft[key];
    if (raw === undefined) continue;
    const parsed = Number(raw);
    if (raw.trim() !== '' && Number.isFinite(parsed) && parsed > 0 && parsed <= MAX_VOLUME_ML) {
      result[key] = parsed;
      hasAny = true;
    }
  }
  return hasAny ? result : null;
}

function serializeFormatSettings(
  draft: NormalizedFormatSettings,
  volumeKeys: readonly SampleDefaultVolumeKey[],
): SampleTableFormatSettings {
  const everyRaw = draft.controlEveryRows.trim();
  const everyParsed = /^[1-9]\d{0,2}$/u.test(everyRaw) ? Number(everyRaw) : null;
  const defaultVolumes = serializeVolumes(draft.defaultVolumes, volumeKeys);
  return {
    autoId: draft.autoId,
    sampleIdPrefix: draft.sampleIdPrefix,
    designMode: draft.designMode,
    sequenceOrder: draft.sequenceOrder,
    controlAtStart: draft.controlAtStart,
    controlEveryRows: everyParsed,
    controlAtEnd: draft.controlAtEnd,
    defaultVolumes,
    requireComplete: draft.requireComplete,
  };
}

function isValidVolumeText(raw: string): boolean {
  const trimmed = raw.trim();
  if (!trimmed || /[eE]/u.test(trimmed)) return false;
  const parsed = Number(trimmed);
  return Number.isFinite(parsed) && parsed > 0 && parsed <= MAX_VOLUME_ML;
}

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

function cleanChoices(choices: readonly string[]): string[] {
  return [...new Set(choices.map((item) => item.trim()).filter(Boolean))];
}

function normalizeCustomColumn(column: SampleColumn): SampleColumn {
  return {
    ...column,
    name: column.name.trim(),
    unit: column.unit?.trim() || null,
    choices: column.kind === 'DataEntry' ? [] : cleanChoices(column.choices),
    ...(column.dataProtection ? { dataProtection: true } : { dataProtection: undefined }),
  };
}

function SettingsGroup({ title, children, initial = true }: { title: string; children: ReactNode; initial?: boolean }) {
  const [expanded, setExpanded] = useState(initial);
  const Icon = expanded ? ChevronDown : ChevronRight;
  return (
    <Box sx={{ borderBottom: '1px solid var(--wb-rule-subtle)' }}>
      <ButtonBase
        type="button"
        aria-expanded={expanded}
        onClick={() => setExpanded((prev) => !prev)}
        sx={{
          px: 'var(--wb-inset)',
          py: 0.75,
          width: '100%',
          gap: 1,
          justifyContent: 'flex-start',
          bgcolor: 'var(--wb-subtle)',
        }}
      >
        <Icon size={15} aria-hidden="true" />
        <Typography variant="h3" component="span">{title}</Typography>
      </ButtonBase>
      {expanded && <Stack sx={{ p: 'var(--wb-inset)', gap: 'var(--wb-form-gap)' }}>{children}</Stack>}
    </Box>
  );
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
  | {
      frozenRevision?: never;
      stale: boolean;
      notice?: string;
      onDirty: (dirty: boolean) => void;
      onApply: (
        value?: SampleTableDisplay,
        preparationMode?: SamplePreparationMode,
        replicates?: number,
        templatePatch?: TemplateApplyPatch,
      ) => void;
    }
);

export function MethodSampleDisplayWorkspace({
  active, stale, notice, frozenRevision, methodName, methodType, template, sipper, autoSampler, targetTemperature, cellSlots, preparation, initialColumnId,
  onDirty, onApply, onClose,
}: Props) {
  const { t } = useTranslation('methods');
  const readOnly = frozenRevision !== undefined;
  const locked = readOnly || !!stale;
  const quantified = isQuant(methodType);

  const [initialCustomColumns] = useState<SampleColumn[]>(() => structuredClone(template.columns));
  const [draftCustomColumns, setDraftCustomColumns] = useState<SampleColumn[]>(initialCustomColumns);
  const [favorites, setFavorites] = useState<FavoriteColumn[]>(readFavoriteColumns);
  const [favoriteError, setFavoriteError] = useState('');
  const [addMenuAnchor, setAddMenuAnchor] = useState<HTMLElement | null>(null);

  const [initialMode] = useState<SamplePreparationMode>(() => {
    if (template.preparationMode === 'DissolvedSolid' || template.preparationMode === 'DissolvedAndDilution') return template.preparationMode;
    return 'Concentration';
  });
  const [draftMode, setDraftMode] = useState(initialMode);

  const [initialNonQuantPrep] = useState<string>(() => effectiveSamplePreparationMode(methodType, template.preparationMode));
  const [draftNonQuantPrep, setDraftNonQuantPrep] = useState<string>(initialNonQuantPrep);

  const effectivePrepMode = preparation ? draftMode : draftNonQuantPrep;
  const factorVisible = sampleFactorVisible(methodType, effectivePrepMode);
  const columns = useMemo(
    () => samplePasteColumns(
      { ...template, columns: draftCustomColumns },
      quantified,
      factorVisible,
      cellSlots,
      targetTemperature,
      autoSampler,
      sipper,
      effectivePrepMode,
    ),
    [template, draftCustomColumns, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper, effectivePrepMode],
  );
  const [initial] = useState(() => initialize(columns, template.display));
  const [draft, setDraft] = useState(initial);
  const inactiveColumns = useRef(new Map<string, { item: DraftColumn; index: number }>());
  const [selected, setSelected] = useState(() => initial.find(({ columnId }) => columnId === initialColumnId)?.columnId
    ?? initial[0]?.columnId ?? '');

  const [initialFormatSettings] = useState<NormalizedFormatSettings>(() => normalizeInitialFormatSettings(template.formatSettings));
  const [draftFormatSettings, setDraftFormatSettings] = useState<NormalizedFormatSettings>(initialFormatSettings);

  const canChooseReplicates = !readOnly && !preparation && (
    canConfigureSampleReplicates(template, methodType) || (!quantified && methodType !== 'ThermalDenaturation')
  );
  const designLocked = locked || methodType === 'ThermalDenaturation' || (!canChooseReplicates && !quantified);
  const hasSettings = true;
  const [pane, setPane] = useState<'settings' | 'columns'>(() =>
    hasSettings && !readOnly && !initialColumnId ? 'settings' : 'columns');
  const activePane = hasSettings ? pane : 'columns';

  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [confirmApply, setConfirmApply] = useState(false);
  const [initialReplicates] = useState(() => template.replicatesPerSample?.toString() ?? '');
  const [replicates, setReplicates] = useState(initialReplicates);
  const replicatesChanged = canChooseReplicates && initialReplicates !== replicates;
  const replicatesValid = !replicatesChanged || /^[1-9]$/u.test(replicates);
  const effectiveReplicates = /^[1-9]$/u.test(replicates) ? Number(replicates) : (template.replicatesPerSample ?? 1);

  const formatSettingsChanged = JSON.stringify(initialFormatSettings) !== JSON.stringify(draftFormatSettings);
  const nonQuantPrepChanged = !preparation && !readOnly && draftNonQuantPrep !== initialNonQuantPrep;
  const modeChanged = !!preparation && draftMode !== initialMode;
  const activeVolumeKeys = defaultVolumeKeys(effectivePrepMode);

  const controlEveryEnabled = draftFormatSettings.controlEveryRows !== '';
  const controlEveryValid = !controlEveryEnabled || /^[1-9]\d{0,2}$/u.test(draftFormatSettings.controlEveryRows.trim());
  const parsedControlEvery = controlEveryEnabled && controlEveryValid ? Number(draftFormatSettings.controlEveryRows.trim()) : null;

  const prefixError = draftFormatSettings.autoId
    ? !draftFormatSettings.sampleIdPrefix.trim()
      ? t('sampleDisplay.identification.prefixRequired')
      : draftFormatSettings.sampleIdPrefix.length > 64
        ? t('sampleDisplay.identification.prefixTooLong')
        : undefined
    : undefined;

  const invalidVolumeKeys = activeVolumeKeys.filter((key) => {
    const raw = draftFormatSettings.defaultVolumes[key];
    return raw !== undefined && !isValidVolumeText(raw);
  });

  const columnsChanged = JSON.stringify(initialCustomColumns) !== JSON.stringify(draftCustomColumns);

  const customColumnError = useMemo(() => {
    const seen = new Set<string>();
    for (const col of draftCustomColumns) {
      const name = col.name.trim().toLowerCase();
      if (!name) return t('sampleDisplay.columnEditor.nameRequired');
      if (seen.has(name)) return t('sampleDisplay.columnEditor.nameDuplicate');
      seen.add(name);
      if ((col.kind === 'TextSelection' || col.kind === 'SampleTag') && cleanChoices(col.choices).length === 0) {
        return t('sampleDisplay.columnEditor.choicesRequired');
      }
    }
    return undefined;
  }, [draftCustomColumns, t]);

  const stableControlIds = useRef(new Map<string, string>());
  const makeStableId = (slotKey: string) => {
    const existing = stableControlIds.current.get(slotKey);
    if (existing) return existing;
    const next = crypto.randomUUID();
    stableControlIds.current.set(slotKey, next);
    return next;
  };

  const controlsOrOrderChanged =
    draftFormatSettings.sequenceOrder !== initialFormatSettings.sequenceOrder ||
    draftFormatSettings.controlAtStart !== initialFormatSettings.controlAtStart ||
    draftFormatSettings.controlAtEnd !== initialFormatSettings.controlAtEnd ||
    draftFormatSettings.controlEveryRows !== initialFormatSettings.controlEveryRows;

  const volumesChanged = JSON.stringify(initialFormatSettings.defaultVolumes) !== JSON.stringify(draftFormatSettings.defaultVolumes);
  const canUseLegacyReplicatePlan =
    replicatesChanged &&
    !controlsOrOrderChanged &&
    !volumesChanged &&
    !nonQuantPrepChanged &&
    canConfigureSampleReplicates(template, methodType);
  const useArrangePreview = !readOnly && (
    controlsOrOrderChanged ||
    (replicatesChanged && replicatesValid && !canUseLegacyReplicatePlan) ||
    (volumesChanged && isDerivedPreparation(effectivePrepMode) && !!preparation)
  );

  const replicatePlan = useMemo(
    () => replicatesChanged && !useArrangePreview && replicatesValid && canConfigureSampleReplicates(template, methodType)
      ? planSampleReplicates(template, Number(replicates), methodType)
      : null,
    [replicatesChanged, useArrangePreview, replicatesValid, replicates, template, methodType],
  );

  const arrangedPreview = useMemo(() => {
    if (!useArrangePreview) return null;
    const prevVolumes = serializeVolumes(initialFormatSettings.defaultVolumes, activeVolumeKeys);
    const nextVolumes = serializeVolumes(draftFormatSettings.defaultVolumes, activeVolumeKeys);
    return arrangeSampleRows(
      template.rows,
      {
        replicates: effectiveReplicates,
        sequenceOrder: draftFormatSettings.sequenceOrder,
        controlAtStart: draftFormatSettings.controlAtStart,
        controlEveryRows: parsedControlEvery,
        controlAtEnd: draftFormatSettings.controlAtEnd,
        defaultVolumes: nextVolumes,
        previousVolumes: prevVolumes,
        preparationMode: effectivePrepMode,
        applyRowVolumes: !!preparation && isDerivedPreparation(effectivePrepMode),
      },
      makeStableId,
    );
  }, [
    useArrangePreview,
    template.rows,
    effectiveReplicates,
    draftFormatSettings.sequenceOrder,
    draftFormatSettings.controlAtStart,
    draftFormatSettings.controlAtEnd,
    draftFormatSettings.defaultVolumes,
    initialFormatSettings.defaultVolumes,
    parsedControlEvery,
    effectivePrepMode,
    activeVolumeKeys,
    preparation,
  ]);

  const replicatePreview = useMemo(() => replicatePlan?.apply(), [replicatePlan]);
  const previewRows = arrangedPreview?.rows ?? replicatePreview?.rows ?? template.rows;

  const replicateError = replicatesChanged && (
    !replicatesValid || (!useArrangePreview && !replicatePreview)
  );
  const replicateErrorText = !replicatesValid
    ? t('sampleDisplay.invalidReplicateInt')
    : t('sampleDisplay.cannotResizeTemplate');

  const removedCustomColumns = initialCustomColumns.filter(
    (col) => !draftCustomColumns.some((next) => next.id === col.id),
  );
  const deletedColumnsWithData = removedCustomColumns.filter((col) =>
    template.rows.some((row) => {
      const value = row.values[col.id];
      return typeof value === 'string' && value.trim().length > 0;
    }),
  );
  const removedRowCount = arrangedPreview?.removed ?? replicatePlan?.removed ?? 0;

  // Detect default volume overwrite on Quant rows or non-Quant rows that already have a default/value.
  const overwrittenVolumeCount = useMemo(() => {
    if (arrangedPreview && arrangedPreview.overwrittenVolumeRows.length > 0) {
      return arrangedPreview.overwrittenVolumeRows.length;
    }
    if (!preparation && volumesChanged) {
      const changedKeys = activeVolumeKeys.filter(
        (key) => initialFormatSettings.defaultVolumes[key] !== undefined &&
          draftFormatSettings.defaultVolumes[key] !== undefined &&
          initialFormatSettings.defaultVolumes[key] !== draftFormatSettings.defaultVolumes[key],
      );
      if (changedKeys.length > 0 && template.rows.length > 0) {
        return template.rows.length;
      }
    }
    return 0;
  }, [arrangedPreview, preparation, volumesChanged, activeVolumeKeys, initialFormatSettings.defaultVolumes, draftFormatSettings.defaultVolumes, template.rows.length]);

  const draggedColumn = useRef<string>(undefined);
  const [dropColumn, setDropColumn] = useState<string>();
  const current = draft.find((item) => item.columnId === selected);
  const definition = columns.find((item) => item.id === selected);
  const currentCustom = draftCustomColumns.find((item) => item.id === selected);
  const definitions = new Map(columns.map((item) => [item.id, item]));
  const display: SampleTableDisplay = { columns: draft.map(preference) };

  const unsupportedUnit = preparation?.concentrationUnit !== dissolvedSolidUnit;
  const cannotChoosePreparation = (mode: SamplePreparationMode) =>
    (isDerivedPreparation(mode) && unsupportedUnit) || (mode === 'DissolvedAndDilution' && !preparation?.supportsDilution);

  const formatBaseline = nonQuantPrepChanged ? initialize(columns, template.display) : initial;
  const formatDirty = isPending(formatBaseline, draft);
  const dirty = !readOnly && (
    formatDirty || modeChanged || replicatesChanged || formatSettingsChanged || columnsChanged || nonQuantPrepChanged
  );
  const invalid = readOnly ? undefined : draft.find(invalidDigits);
  const slot = current ? draft.indexOf(current) : -1;
  // Preserve a legacy order for this edit session. New and already aligned layouts
  // keep the reference's two identity anchors without reordering a saved method.
  const firstMovableSlot = initial[0]?.columnId === 'sampleId' && initial[1]?.columnId === 'type' ? 2 : 0;

  const hasTagColumn = draftCustomColumns.some((col) => col.kind === 'SampleTag');
  const nextIdPreview = nextSampleId(previewRows, draftFormatSettings.sampleIdPrefix);

  const titleId = useId();
  const discardTitleId = useId();
  const applyTitleId = useId();
  const paneId = useId();
  const titleRef = useRef<HTMLElement>(null);
  const workspaceRef = useRef<HTMLDivElement>(null);
  const lastFocusedRef = useRef<HTMLElement | null>(null);
  const selectedRowRef = useRef<HTMLLIElement>(null);
  const digitsRef = useRef<HTMLInputElement>(null);
  const focusDigits = useRef(false);
  const replicateRef = useRef<HTMLInputElement>(null);
  const focusReplicates = useRef(false);

  const dialogOpen = confirmDiscard || confirmApply;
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

  function notifyDirty(nextDirty: boolean) {
    if (onDirty && !stale) onDirty(nextDirty);
  }

  function inspectColumn(id: string) {
    if (hasSettings) setPane('columns');
    setSelected(id);
  }

  function stage(next: DraftColumn[]) {
    if (!onDirty || stale) return;
    notifyDirty(
      isPending(formatBaseline, next) || modeChanged || replicatesChanged || formatSettingsChanged || columnsChanged || nonQuantPrepChanged,
    );
    setDraft(next);
  }

  function stageFormatSettings(patch: Partial<NormalizedFormatSettings>) {
    if (!onDirty || locked) return;
    const next = { ...draftFormatSettings, ...patch };
    setDraftFormatSettings(next);
    notifyDirty(
      formatDirty || modeChanged || replicatesChanged ||
      JSON.stringify(initialFormatSettings) !== JSON.stringify(next) ||
      columnsChanged || nonQuantPrepChanged,
    );
  }

  function stagePreparation(next: SamplePreparationMode) {
    if (!onDirty || !preparation || stale || cannotChoosePreparation(next)) return;
    notifyDirty(formatDirty || next !== initialMode || replicatesChanged || formatSettingsChanged || columnsChanged);
    setDraftMode(next);
  }

  function stageNonQuantPreparation(next: NonQuantPreparationMode) {
    if (!onDirty || preparation || locked) return;
    const nextColumns = samplePasteColumns(
      { ...template, columns: draftCustomColumns }, false, sampleFactorVisible(methodType, next),
      cellSlots, targetTemperature, autoSampler, sipper, next,
    );
    const defaults = initialize(nextColumns, template.display);
    const available = new Set(defaults.map(item => item.columnId));
    const updated = draft.filter((item, index) => {
      if (available.has(item.columnId)) return true;
      inactiveColumns.current.set(item.columnId, { item, index });
      return false;
    });
    defaults.forEach((item, index) => {
      if (updated.some(entry => entry.columnId === item.columnId)) return;
      const cached = inactiveColumns.current.get(item.columnId);
      updated.splice(cached?.index ?? index, 0, cached?.item ?? item);
    });
    if (!available.has(selected)) setSelected(updated[0]?.columnId ?? '');
    setDraft(updated);
    setDraftNonQuantPrep(next);
    notifyDirty(
      isPending(defaults, updated) || replicatesChanged || formatSettingsChanged || columnsChanged || next !== initialNonQuantPrep,
    );
  }

  function change(update: Partial<DraftColumn>, id = selected) {
    stage(draft.map((item) => item.columnId === id ? { ...item, ...update } : item));
  }

  function canMove(from: number, to: number) {
    return !locked && from !== to && from >= firstMovableSlot && from < draft.length &&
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
    notifyDirty(formatDirty || modeChanged || next !== initialReplicates || formatSettingsChanged || columnsChanged || nonQuantPrepChanged);
    setReplicates(next);
  }

  function updateCustomColumn(id: string, patch: Partial<SampleColumn>) {
    if (!onDirty || locked) return;
    const nextCustom = draftCustomColumns.map((col) => col.id === id ? { ...col, ...patch } : col);
    setDraftCustomColumns(nextCustom);
    let nextDraft = draft;
    if (patch.required === true) {
      nextDraft = draft.map((item) => item.columnId === id ? { ...item, hidden: false } : item);
      setDraft(nextDraft);
    } else if (patch.fieldType === 'Text') {
      nextDraft = draft.map((item) => item.columnId === id ? { ...item, mode: 'Automatic', digits: '3' } : item);
      setDraft(nextDraft);
    }
    notifyDirty(
      isPending(formatBaseline, nextDraft) || modeChanged || replicatesChanged || formatSettingsChanged ||
      JSON.stringify(initialCustomColumns) !== JSON.stringify(nextCustom) || nonQuantPrepChanged,
    );
  }

  function addCustomColumn(spec: {
    kind: 'DataEntry' | 'TextSelection' | 'SampleTag';
    name: string;
    fieldType: 'Text' | 'Number' | 'Enum';
    unit?: string | null;
    required?: boolean;
    choices?: string[];
    dataProtection?: boolean;
  }) {
    if (!onDirty || locked) return;
    const id = crypto.randomUUID();
    const column: SampleColumn = {
      id,
      name: spec.name,
      kind: spec.kind,
      fieldType: spec.fieldType,
      unit: spec.unit ?? null,
      required: spec.required ?? false,
      choices: spec.kind === 'DataEntry' ? [] : (spec.choices ?? []),
      ...(spec.dataProtection ? { dataProtection: true } : {}),
    };
    const nextCustom = [...draftCustomColumns, column];
    const nextDraft = [...draft, { columnId: id, hidden: false, mode: 'Automatic' as PrecisionMode, digits: '3' }];
    setDraftCustomColumns(nextCustom);
    setDraft(nextDraft);
    setSelected(id);
    setAddMenuAnchor(null);
    notifyDirty(true);
  }

  function deleteSelectedColumn() {
    if (!onDirty || locked || !currentCustom) return;
    const idx = draft.findIndex((item) => item.columnId === currentCustom.id);
    const nextCustom = draftCustomColumns.filter((col) => col.id !== currentCustom.id);
    const nextDraft = draft.filter((item) => item.columnId !== currentCustom.id);
    setDraftCustomColumns(nextCustom);
    setDraft(nextDraft);
    const fallback = nextDraft[Math.max(0, idx - 1)]?.columnId ?? '';
    setSelected(fallback);
    notifyDirty(
      isPending(formatBaseline, nextDraft) || modeChanged || replicatesChanged || formatSettingsChanged ||
      JSON.stringify(initialCustomColumns) !== JSON.stringify(nextCustom) || nonQuantPrepChanged,
    );
  }

  const normalizedName = (value: string) => value.trim().toLowerCase();
  const currentFavorite = currentCustom
    ? favorites.some((fav) => normalizedName(fav.name) === normalizedName(currentCustom.name))
    : false;

  function toggleFavorite() {
    if (!currentCustom || currentCustom.kind === 'SampleTag' || locked) return;
    setFavoriteError('');
    const targetName = normalizedName(currentCustom.name);
    const next: FavoriteColumn[] = currentFavorite
      ? favorites.filter((fav) => normalizedName(fav.name) !== targetName)
      : [...favorites, {
          name: currentCustom.name.trim(),
          kind: currentCustom.kind === 'TextSelection' ? 'TextSelection' : 'DataEntry',
          fieldType: currentCustom.fieldType === 'Enum' ? 'Enum' : currentCustom.fieldType === 'Number' ? 'Number' : 'Text',
          unit: currentCustom.unit?.trim() || null,
          required: currentCustom.required,
          choices: currentCustom.kind === 'TextSelection' ? cleanChoices(currentCustom.choices) : [],
          ...(currentCustom.dataProtection ? { dataProtection: true } : {}),
        }];
    try {
      localStorage.setItem(FAVORITES_STORAGE_KEY, JSON.stringify(next));
      setFavorites(next);
    } catch {
      setFavoriteError(t('sampleDisplay.columnEditor.favoriteStorageError'));
    }
  }

  const blocked = !dirty || !!invalid || stale || (modeChanged && cannotChoosePreparation(draftMode)) ||
    replicateError || Boolean(prefixError) || !controlEveryValid || invalidVolumeKeys.length > 0 || Boolean(customColumnError);

  const hasDataLoss = removedRowCount > 0 || deletedColumnsWithData.length > 0 || overwrittenVolumeCount > 0;
  const onlyReplicateResizeLoss = removedRowCount > 0 && deletedColumnsWithData.length === 0 && overwrittenVolumeCount === 0;

  function apply(confirmed = false) {
    if (!onApply || blocked) return;
    if (!confirmed && hasDataLoss) {
      setConfirmApply(true);
      return;
    }
    setConfirmApply(false);
    const currentDisplay = formatDirty ? display : undefined;
    const currentPreparation = modeChanged ? draftMode : undefined;

    const needsPatch = formatSettingsChanged || columnsChanged || nonQuantPrepChanged || Boolean(arrangedPreview);
    if (!needsPatch) {
      if (replicatePlan) onApply(currentDisplay, currentPreparation, Number(replicates));
      else if (modeChanged) onApply(currentDisplay, currentPreparation);
      else onApply(display);
      return;
    }

    const patch: TemplateApplyPatch = {};
    if (columnsChanged) {
      patch.columns = draftCustomColumns.map(normalizeCustomColumn);
    }
    if (arrangedPreview) {
      patch.rows = arrangedPreview.rows;
    }
    if (formatSettingsChanged) {
      patch.formatSettings = serializeFormatSettings(draftFormatSettings, activeVolumeKeys);
    }
    if (nonQuantPrepChanged) {
      patch.preparationMode = draftNonQuantPrep;
    }
    const nextReplicates = replicatesChanged && replicatesValid ? Number(replicates) : undefined;
    onApply(currentDisplay, currentPreparation, nextReplicates, patch);
  }

  function close() {
    if (dirty) setConfirmDiscard(true);
    else onClose();
  }

  const previewTemplate: SampleTemplate = {
    ...template,
    rows: previewRows,
    columns: draftCustomColumns,
    display,
    preparationMode: modeChanged ? draftMode : nonQuantPrepChanged ? draftNonQuantPrep : template.preparationMode,
    formatSettings: formatSettingsChanged ? serializeFormatSettings(draftFormatSettings, activeVolumeKeys) : template.formatSettings,
  };

  return (
    <Box
      ref={workspaceRef}
      className="wb-workspace"
      sx={{ height: '100%' }}
      data-document-shortcuts="local"
      aria-labelledby={titleId}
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
          confirmDiscard || confirmApply ||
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
      }}
    >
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
                <Typography variant="body2" color="text.secondary" role="status">
                  {t('sampleDisplay.rowCount', { count: previewRows.length })}
                </Typography>
              </Stack>
              <Box sx={{ flex: 1, minHeight: 0 }}>
                <MethodSampleGrid
                  template={readOnly ? template : previewTemplate}
                  effectiveConcentrations={modeChanged ? undefined : preparation?.effective}
                  quantified={quantified}
                  factorVisible={factorVisible}
                  autoSampler={autoSampler}
                  targetTemperature={targetTemperature}
                  cellSlots={cellSlots}
                  sipper={sipper}
                  fieldErrors={{}}
                  previewSelectedColumn={activePane === 'columns' ? selected : ''}
                  onInspectColumn={(id) => { if (draft.some((item) => item.columnId === id)) inspectColumn(id); }}
                />
              </Box>
            </Stack>
          </Panel>
          <Separator className="wb-splitter" aria-label={t('sampleDisplay.splitterLabel')} />
          <Panel defaultSize="348px" minSize="260px" maxSize="500px">
            <Stack
              component="aside"
              aria-label={t('sampleDisplay.formatSettingsLabel')}
              sx={{ height: '100%', overflow: 'auto', bgcolor: 'var(--wb-surface)' }}
            >
              <Tabs
                value={activePane}
                variant="fullWidth"
                sx={{
                  minHeight: 'var(--wb-panel-header)',
                  borderBottom: '1px solid var(--wb-rule-header)',
                  bgcolor: 'var(--wb-subtle)',
                  flexShrink: 0,
                  '& .MuiTab-root': { minHeight: 'var(--wb-panel-header)', py: 0 },
                }}
                onChange={(_, next: 'settings' | 'columns') => {
                  if (next === 'settings') endColumnDrag();
                  setPane(next);
                }}
                aria-label={t('sampleDisplay.formatTabsLabel')}
              >
                <Tab value="settings" label={t('sampleDisplay.settingsTab')} id={`${paneId}-settings-tab`} aria-controls={`${paneId}-settings`} />
                <Tab value="columns" label={t('sampleDisplay.columnsTab')} id={`${paneId}-columns-tab`} aria-controls={`${paneId}-columns`} />
              </Tabs>

              {invalid && (
                <Alert
                  severity="error"
                  icon={false}
                  sx={{ mx: 'var(--wb-inset)', mt: 1 }}
                  action={
                    <Button
                      size="small"
                      color="inherit"
                      onClick={() => {
                        if (selected === invalid.columnId && activePane === 'columns') digitsRef.current?.focus();
                        else { focusDigits.current = true; inspectColumn(invalid.columnId); }
                      }}
                    >
                      {t('sampleDisplay.locateDigits')}
                    </Button>
                  }
                >
                  {t('sampleDisplay.invalidDigitsAlert', { column: definitions.get(invalid.columnId)?.title ?? t('sampleDisplay.defaultColumnName') })}
                </Alert>
              )}

              {replicateError && activePane === 'columns' && (
                <Alert
                  severity="error"
                  sx={{ mx: 'var(--wb-inset)', mt: 1 }}
                  action={
                    <Button
                      size="small"
                      color="inherit"
                      disabled={stale}
                      onClick={() => {
                        endColumnDrag();
                        focusReplicates.current = true;
                        setPane('settings');
                      }}
                    >
                      {t('sampleDisplay.locateReplicates')}
                    </Button>
                  }
                >
                  {replicateErrorText}
                </Alert>
              )}

              {customColumnError && activePane === 'settings' && (
                <Alert severity="error" sx={{ mx: 'var(--wb-inset)', mt: 1 }}>
                  {customColumnError}
                </Alert>
              )}

              <Box role="tabpanel" id={`${paneId}-settings`} aria-labelledby={`${paneId}-settings-tab`} hidden={activePane !== 'settings'}>
                <SettingsGroup title={t('sampleDisplay.groups.identification')} initial={false}>
                  <FormSelect<'auto' | 'manual'>
                    label={t('sampleDisplay.identification.sampleIdLabel')}
                    disabled={locked}
                    value={draftFormatSettings.autoId ? 'auto' : 'manual'}
                    onChange={(value) => stageFormatSettings({ autoId: value === 'auto' })}
                    options={[
                      { value: 'auto', label: t('sampleDisplay.identification.autoOption') },
                      { value: 'manual', label: t('sampleDisplay.identification.manualOption') },
                    ]}
                  />
                  <FormInput
                    label={t('sampleDisplay.identification.prefixLabel')}
                    disabled={locked || !draftFormatSettings.autoId}
                    value={draftFormatSettings.sampleIdPrefix}
                    error={prefixError}
                    onChange={(event) => stageFormatSettings({ sampleIdPrefix: event.target.value })}
                  />
                  {draftFormatSettings.autoId && (
                    <Typography variant="body2" color="text.secondary">
                      {t('sampleDisplay.identification.nextId', { name: nextIdPreview })}
                    </Typography>
                  )}
                </SettingsGroup>

                <SettingsGroup title={t('sampleDisplay.groups.design')}>
                  <FormSelect<SampleDesignMode>
                    label={t('sampleDisplay.design.modeLabel')}
                    disabled={designLocked}
                    value={draftFormatSettings.designMode}
                    onChange={(designMode) => stageFormatSettings({ designMode })}
                    options={[
                      { value: 'Replicates', label: t('sampleDisplay.design.modeReplicates') },
                      { value: 'Measurements', label: t('sampleDisplay.design.modeMeasurements') },
                    ]}
                  />
                  <FormNumberInput
                    label={draftFormatSettings.designMode === 'Replicates'
                      ? t('sampleDisplay.replicatesLabel')
                      : t('sampleDisplay.design.measurementsLabel')}
                    inputRef={replicateRef}
                    integer
                    min={1}
                    max={9}
                    placeholder={t('sampleDisplay.replicatesPlaceholder')}
                    value={replicates}
                    disabled={stale || !canChooseReplicates}
                    onValueChange={stageReplicates}
                    error={replicateError ? replicateErrorText : undefined}
                    hint={!canChooseReplicates
                      ? t(readOnly ? 'sampleDisplay.replicatesReadOnlyHelper' : 'sampleDisplay.replicatesUnsupportedHelper')
                      : undefined}
                  />
                  <FormSelect<SampleSequenceOrder>
                    label={t('sampleDisplay.design.sequenceLabel')}
                    disabled={designLocked}
                    value={draftFormatSettings.sequenceOrder}
                    onChange={(sequenceOrder) => stageFormatSettings({ sequenceOrder })}
                    options={[
                      { value: 'BySample', label: t('sampleDisplay.design.bySample') },
                      {
                        value: 'ByReplicate',
                        label: draftFormatSettings.designMode === 'Replicates'
                          ? t('sampleDisplay.design.byReplicate')
                          : t('sampleDisplay.design.byMeasurement'),
                      },
                    ]}
                  />
                </SettingsGroup>

                <SettingsGroup title={t('sampleDisplay.groups.controls')}>
                  <FormControlLabel
                    disabled={designLocked}
                    label={t('sampleDisplay.controls.atStart')}
                    control={
                      <Checkbox
                        size="small"
                        checked={draftFormatSettings.controlAtStart}
                        onChange={(_, controlAtStart) => stageFormatSettings({ controlAtStart })}
                      />
                    }
                  />
                  <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
                    <FormControlLabel
                      disabled={designLocked}
                      label={t('sampleDisplay.controls.every')}
                      control={
                        <Checkbox
                          size="small"
                          checked={controlEveryEnabled}
                          onChange={(_, checked) => stageFormatSettings({ controlEveryRows: checked ? '5' : '' })}
                        />
                      }
                    />
                    <FormNumberInput
                      ariaLabel={t('sampleDisplay.controls.intervalAria')}
                      integer
                      min={1}
                      max={999}
                      unit={t('sampleDisplay.controls.rowsUnit')}
                      sx={{ width: 150 }}
                      disabled={designLocked || !controlEveryEnabled}
                      value={draftFormatSettings.controlEveryRows}
                      onValueChange={(controlEveryRows) => stageFormatSettings({ controlEveryRows })}
                      error={!controlEveryValid ? t('sampleDisplay.controls.invalidInterval') : undefined}
                    />
                  </Stack>
                  <FormControlLabel
                    disabled={designLocked}
                    label={t('sampleDisplay.controls.atEnd')}
                    control={
                      <Checkbox
                        size="small"
                        checked={draftFormatSettings.controlAtEnd}
                        onChange={(_, controlAtEnd) => stageFormatSettings({ controlAtEnd })}
                      />
                    }
                  />
                </SettingsGroup>

                <SettingsGroup title={t('sampleDisplay.groups.preparation')}>
                  {preparation ? (
                    <FormSelect<SamplePreparationMode>
                      label={t('sampleDisplay.preparationModeLabel')}
                      value={draftMode}
                      disabled={locked}
                      onChange={stagePreparation}
                      hint={unsupportedUnit
                        ? t('sampleDisplay.preparationUnitWarning')
                        : draftMode === 'DissolvedAndDilution'
                          ? t('sampleDisplay.preparationDilutionHelper')
                          : draftMode === 'DissolvedSolid'
                            ? t('sampleDisplay.preparationDissolvedHelper')
                            : t('sampleDisplay.preparationManualHelper')}
                      options={[
                        { value: 'Concentration', label: samplePreparationLabels.Concentration },
                        { value: 'DissolvedSolid', label: samplePreparationLabels.DissolvedSolid, disabled: unsupportedUnit },
                        ...(preparation.supportsDilution
                          ? [{ value: 'DissolvedAndDilution' as const, label: samplePreparationLabels.DissolvedAndDilution, disabled: unsupportedUnit }]
                          : []),
                      ]}
                    />
                  ) : (
                    <FormSelect<NonQuantPreparationMode>
                      label={t('sampleDisplay.preparationModeLabel')}
                      value={draftNonQuantPrep as NonQuantPreparationMode}
                      disabled={locked}
                      onChange={stageNonQuantPreparation}
                      options={nonQuantPreparationOptions(methodType).map((value) => ({
                        value,
                        label: nonQuantPreparationLabels[value],
                      }))}
                    />
                  )}

                  {activeVolumeKeys.map((key) => {
                    const enabled = key in draftFormatSettings.defaultVolumes;
                    const raw = draftFormatSettings.defaultVolumes[key] ?? '';
                    const volumeLabel = t(`sampleDisplay.volumes.${key}`);
                    const volumeInvalid = enabled && !isValidVolumeText(raw);
                    return (
                      <Stack key={key} direction="row" spacing={1} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                        <FormControlLabel
                          disabled={locked}
                          label={volumeLabel}
                          control={
                            <Checkbox
                              size="small"
                              checked={enabled}
                              onChange={(_, checked) => {
                                const nextVolumes = { ...draftFormatSettings.defaultVolumes };
                                if (checked) nextVolumes[key] = '1';
                                else delete nextVolumes[key];
                                stageFormatSettings({ defaultVolumes: nextVolumes });
                              }}
                            />
                          }
                        />
                        <FormNumberInput
                          ariaLabel={volumeLabel}
                          positive
                          max={MAX_VOLUME_ML}
                          unit="mL"
                          sx={{ width: 136, flexShrink: 0 }}
                          disabled={locked || !enabled}
                          value={raw}
                          onValueChange={(value) => {
                            stageFormatSettings({
                              defaultVolumes: { ...draftFormatSettings.defaultVolumes, [key]: value },
                            });
                          }}
                          error={volumeInvalid ? t('sampleDisplay.volumes.invalidVolume') : undefined}
                        />
                      </Stack>
                    );
                  })}

                  <FormControlLabel
                    disabled={locked}
                    label={t('sampleDisplay.requireComplete')}
                    control={
                      <Checkbox
                        size="small"
                        checked={draftFormatSettings.requireComplete}
                        onChange={(_, requireComplete) => stageFormatSettings({ requireComplete })}
                      />
                    }
                  />
                </SettingsGroup>
              </Box>

              <Box
                role="tabpanel"
                id={`${paneId}-columns`}
                aria-labelledby={`${paneId}-columns-tab`}
                hidden={activePane !== 'columns'}
                sx={{ p: 'var(--wb-inset)' }}
              >
                <Stack spacing={1}>
                  <Stack direction="row" role="group" aria-label={t('sampleDisplay.columnActionsLabel')} spacing={0.5} sx={{ alignItems: 'center' }}>
                    <Button
                      size="small"
                      disabled={locked}
                      startIcon={<Plus size={15} aria-hidden="true" />}
                      onClick={(event) => setAddMenuAnchor(event.currentTarget)}
                    >
                      {t('sampleDisplay.columnEditor.addColumn')}
                    </Button>
                    <Menu
                      anchorEl={addMenuAnchor}
                      open={Boolean(addMenuAnchor)}
                      onClose={() => setAddMenuAnchor(null)}
                    >
                      <MenuItem
                        onClick={() => addCustomColumn({
                          kind: 'DataEntry',
                          name: '',
                          fieldType: 'Text',
                          choices: [],
                        })}
                      >
                        {t('sampleTemplate.columnKinds.DataEntry')}
                      </MenuItem>
                      <MenuItem
                        onClick={() => addCustomColumn({
                          kind: 'TextSelection',
                          name: '',
                          fieldType: 'Enum',
                          choices: [],
                        })}
                      >
                        {t('sampleTemplate.columnKinds.TextSelection')}
                      </MenuItem>
                      <MenuItem
                        disabled={hasTagColumn}
                        onClick={() => addCustomColumn({
                          kind: 'SampleTag',
                          name: 'Sample Tag',
                          fieldType: 'Enum',
                          choices: [],
                        })}
                      >
                        {t('sampleTemplate.columnKinds.SampleTag')}
                      </MenuItem>
                      {favorites.map((fav) => (
                        <MenuItem
                          key={fav.name}
                          disabled={draftCustomColumns.some((col) => normalizedName(col.name) === normalizedName(fav.name))}
                          onClick={() => addCustomColumn(fav)}
                        >
                          <Star size={14} aria-hidden="true" style={{ marginRight: 6 }} />
                          {fav.name}
                        </MenuItem>
                      ))}
                    </Menu>
                    <IconButton
                      aria-label={t('sampleDisplay.moveColumnUp')}
                      title={t('sampleDisplay.moveColumnUp')}
                      disabled={!canMove(slot, slot - 1)}
                      onClick={() => move(slot, slot - 1)}
                    >
                      <ArrowUpwardIcon sx={{ fontSize: 'var(--wb-toolbar-icon)' }} />
                    </IconButton>
                    <IconButton
                      aria-label={t('sampleDisplay.moveColumnDown')}
                      title={t('sampleDisplay.moveColumnDown')}
                      disabled={!canMove(slot, slot + 1)}
                      onClick={() => move(slot, slot + 1)}
                    >
                      <ArrowDownwardIcon sx={{ fontSize: 'var(--wb-toolbar-icon)' }} />
                    </IconButton>
                    <IconButton
                      aria-label={t('sampleDisplay.columnEditor.deleteColumn')}
                      title={t('sampleDisplay.columnEditor.deleteColumn')}
                      disabled={locked || !currentCustom}
                      onClick={deleteSelectedColumn}
                    >
                      <Trash2 size={15} aria-hidden="true" />
                    </IconButton>
                  </Stack>

                  {customColumnError && (
                    <Alert severity="error">{customColumnError}</Alert>
                  )}

                  <Box
                    component="ol"
                    aria-label={t('sampleDisplay.columnOrderLabel')}
                    sx={{
                      maxHeight: 'calc(8 * var(--wb-control, 30px) + 2px)',
                      overflow: 'auto',
                      listStyle: 'none',
                      m: 0,
                      p: 0,
                      border: '1px solid var(--wb-rule)',
                    }}
                  >
                    {columns.filter(column => column.preparation).map(({ id, title, unit }) => (
                      <Typography component="li" key={id} variant="body2" sx={{ px: 1, py: 0.5 }}>
                        {title}{unit && ` (${unit})`}
                      </Typography>
                    ))}
                    {draft.map(({ columnId, hidden }, index) => {
                      const movable = !locked && index >= firstMovableSlot;
                      const column = definitions.get(columnId);
                      const custom = draftCustomColumns.find((col) => col.id === columnId);
                      const columnTitle = custom
                        ? (custom.name || t('sampleTemplate.columnKinds.' + custom.kind, { defaultValue: custom.kind }))
                        : (column?.title ?? columnId);
                      const required = custom ? custom.required : (!!column && requiredDisplayColumn(column));
                      const dragSource = () => draft.findIndex((item) => item.columnId === draggedColumn.current);
                      return (
                        <Stack
                          component="li"
                          key={columnId}
                          data-format-column={columnId}
                          ref={columnId === selected ? selectedRowRef : undefined}
                          direction="row"
                          spacing={0.5}
                          onDragOver={(event) => {
                            if (!active || !canMove(dragSource(), index) || !event.dataTransfer.types.includes(COLUMN_DRAG_MIME)) return;
                            event.preventDefault();
                            event.dataTransfer.dropEffect = 'move';
                            setDropColumn(columnId);
                          }}
                          onDragLeave={(event) => {
                            if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget))
                              setDropColumn((prev) => prev === columnId ? undefined : prev);
                          }}
                          onDrop={(event) => {
                            if (!active || !canMove(dragSource(), index) ||
                              event.dataTransfer.getData(COLUMN_DRAG_MIME) !== draggedColumn.current) return;
                            event.preventDefault();
                            move(dragSource(), index);
                            endColumnDrag();
                          }}
                          sx={{
                            px: 0.5,
                            minHeight: 'var(--wb-control, 30px)',
                            alignItems: 'center',
                            overflowWrap: 'anywhere',
                            bgcolor: columnId === selected ? 'action.selected' : undefined,
                            boxShadow: columnId === dropColumn ? 'inset 0 0 0 1px var(--wb-accent)' : undefined,
                          }}
                        >
                          <Box component="span" aria-hidden="true" sx={{ minWidth: 18, display: 'flex' }}>
                            {movable ? (
                              <Box
                                component="span"
                                draggable
                                title={t('sampleDisplay.dragColumnTitle')}
                                sx={{ display: 'flex', cursor: 'grab' }}
                                onDragStart={(event) => {
                                  if (!active || !movable) { event.preventDefault(); return; }
                                  draggedColumn.current = columnId;
                                  event.dataTransfer.effectAllowed = 'move';
                                  event.dataTransfer.setData(COLUMN_DRAG_MIME, columnId);
                                }}
                                onDragEnd={endColumnDrag}
                              >
                                <DragIndicatorIcon sx={{ fontSize: 'var(--wb-toolbar-icon)', color: 'text.secondary' }} />
                              </Box>
                            ) : (
                              <LockOutlinedIcon sx={{ fontSize: 'var(--wb-toolbar-icon)', color: 'text.secondary' }} />
                            )}
                          </Box>
                          <Checkbox
                            size="small"
                            checked={!hidden}
                            disabled={!active || locked || !column || required}
                            title={required ? t('sampleDisplay.requiredCannotHide') : undefined}
                            slotProps={{
                              input: {
                                'aria-label': t('sampleDisplay.showColumn', { column: columnTitle }),
                                'aria-description': required ? t('sampleDisplay.requiredCannotHide') : undefined,
                              },
                            }}
                            onChange={(_, visible) => change({ hidden: !visible }, columnId)}
                            sx={{ px: 0.5, py: 0.25 }}
                          />
                          <Button
                            type="button"
                            size="small"
                            variant="text"
                            color={columnId === selected ? 'primary' : 'inherit'}
                            aria-pressed={columnId === selected}
                            aria-description={required ? t('sampleDisplay.requiredCannotHide') : undefined}
                            disabled={!active || stale}
                            onClick={() => setSelected(columnId)}
                            sx={{
                              flex: 1,
                              minWidth: 0,
                              minHeight: 24,
                              p: 0,
                              justifyContent: 'flex-start',
                              textAlign: 'left',
                              typography: 'body2',
                              textTransform: 'none',
                              '&.Mui-focusVisible': { outline: '2px solid var(--wb-accent)', outlineOffset: -2 },
                            }}
                          >
                            {columnTitle}{hidden ? t('sampleDisplay.hiddenSuffix') : ''}
                          </Button>
                          {required && (
                            <Typography aria-hidden="true" variant="caption" color="text.secondary" sx={{ flexShrink: 0, pr: 0.5 }}>
                              {t('common.required')}
                            </Typography>
                          )}
                        </Stack>
                      );
                    })}
                  </Box>

                  {current && definition && (
                    <Stack component="section" aria-labelledby={`${paneId}-properties`} sx={{ gap: 'var(--wb-form-gap)' }}>
                      <Stack direction="row" spacing={1} sx={{ alignItems: 'baseline', justifyContent: 'space-between' }}>
                        <Typography variant="h3" id={`${paneId}-properties`} sx={{ flexShrink: 0 }}>
                          {t('sampleDisplay.columnProperties')}
                        </Typography>
                        <Typography variant="body2" color="text.secondary" sx={{ overflowWrap: 'anywhere', textAlign: 'end' }}>
                          {currentCustom ? currentCustom.kind : definition.title}
                          {!currentCustom && definition.unit && ` (${definition.unit})`}
                        </Typography>
                      </Stack>

                      <FormInput
                        label={t('sampleDisplay.columnEditor.name')}
                        disabled={locked || !currentCustom || currentCustom.kind === 'SampleTag'}
                        value={currentCustom ? currentCustom.name : definition.title}
                        onChange={(event) => {
                          if (currentCustom) updateCustomColumn(currentCustom.id, { name: event.target.value });
                        }}
                      />

                      {currentCustom && currentCustom.kind !== 'SampleTag' && (
                        <FormControlLabel
                          disabled={locked}
                          label={t('sampleDisplay.columnEditor.mandatory')}
                          control={
                            <Checkbox
                              size="small"
                              checked={currentCustom.required}
                              onChange={(_, required) => updateCustomColumn(currentCustom.id, { required })}
                            />
                          }
                        />
                      )}

                      {currentCustom?.kind === 'DataEntry' && (
                        <>
                          <FormInput
                            label={t('sampleDisplay.columnEditor.units')}
                            disabled={locked}
                            value={currentCustom.unit ?? ''}
                            onChange={(event) => updateCustomColumn(currentCustom.id, { unit: event.target.value })}
                          />
                          <Stack direction="row" spacing={2} sx={{ flexWrap: 'wrap' }}>
                            <FormControlLabel
                              disabled={locked}
                              label={t('sampleDisplay.columnEditor.numbersOnly')}
                              control={
                                <Checkbox
                                  size="small"
                                  checked={currentCustom.fieldType === 'Number'}
                                  onChange={(_, numeric) => updateCustomColumn(currentCustom.id, { fieldType: numeric ? 'Number' : 'Text' })}
                                />
                              }
                            />
                            <FormControlLabel
                              disabled={locked}
                              label={t('sampleDisplay.columnEditor.dataProtection')}
                              control={
                                <Checkbox
                                  size="small"
                                  checked={Boolean(currentCustom.dataProtection)}
                                  onChange={(_, dataProtection) => updateCustomColumn(currentCustom.id, { dataProtection })}
                                />
                              }
                            />
                          </Stack>
                        </>
                      )}

                      {currentCustom && (currentCustom.kind === 'TextSelection' || currentCustom.kind === 'SampleTag') && (
                        <FormInput
                          label={t('sampleDisplay.columnEditor.choicesLabel')}
                          multiline
                          rows={4}
                          disabled={locked}
                          value={currentCustom.choices.join('\n')}
                          onChange={(event) => updateCustomColumn(currentCustom.id, { choices: event.target.value.split('\n') })}
                        />
                      )}

                      {(currentCustom ? currentCustom.fieldType === 'Number' : definition.numeric) && (
                        <>
                          <FormSelect<PrecisionMode>
                            label={t('sampleDisplay.numberFormat')}
                            value={current.mode}
                            disabled={locked}
                            onChange={(mode) => change({ mode, digits: '3' })}
                            options={[
                              { value: 'Automatic', label: t('sampleDisplay.formatAuto') },
                              { value: 'DecimalPlaces', label: t('sampleDisplay.formatDecimalPlaces') },
                              { value: 'SignificantFigures', label: t('sampleDisplay.formatSignificantFigures') },
                            ]}
                          />
                          {current.mode !== 'Automatic' && (
                            <FormNumberInput
                              inputRef={digitsRef}
                              label={current.mode === 'DecimalPlaces'
                                ? t('sampleDisplay.formatDecimalPlaces')
                                : t('sampleDisplay.formatSignificantFigures')}
                              integer
                              min={current.mode === 'DecimalPlaces' ? 0 : 1}
                              max={9}
                              value={current.digits}
                              disabled={locked}
                              onValueChange={(digits) => change({ digits })}
                              error={invalidDigits(current)
                                ? t(current.mode === 'DecimalPlaces' ? 'sampleDisplay.digitsAllowed09' : 'sampleDisplay.digitsAllowed19')
                                : undefined}
                              hint={t(current.mode === 'DecimalPlaces' ? 'sampleDisplay.digitsAllowed09' : 'sampleDisplay.digitsAllowed19')}
                            />
                          )}
                          <FormInput
                            label={t('sampleDisplay.formatExample')}
                            value={invalidDigits(current) ? '—' : displaySampleNumber(NUMBER_FORMAT_EXAMPLE, preference(current))}
                            readOnly
                            onChange={() => undefined}
                            hint={t('sampleDisplay.formatExampleHelper', { example: NUMBER_FORMAT_EXAMPLE })}
                          />
                        </>
                      )}

                      {currentCustom && currentCustom.kind !== 'SampleTag' && (
                        <>
                          <Button
                            size="small"
                            variant="outlined"
                            disabled={locked || (!currentFavorite && Boolean(customColumnError))}
                            startIcon={<Star size={14} aria-hidden="true" />}
                            onClick={toggleFavorite}
                          >
                            {currentFavorite
                              ? t('sampleDisplay.columnEditor.removeFavorite')
                              : t('sampleDisplay.columnEditor.addFavorite')}
                          </Button>
                          {favoriteError && <Alert severity="error">{favoriteError}</Alert>}
                        </>
                      )}
                    </Stack>
                  )}
                </Stack>
              </Box>
            </Stack>
          </Panel>
        </Group>
      </Box>

      <Dialog open={active && confirmApply} onClose={() => setConfirmApply(false)} aria-labelledby={applyTitleId}>
        <DialogTitle id={applyTitleId}>
          {onlyReplicateResizeLoss
            ? t('sampleDisplay.confirmResizeTitle')
            : t('sampleDisplay.confirmDataLossTitle')}
        </DialogTitle>
        <DialogContent>
          {onlyReplicateResizeLoss ? (
            <DialogContentText>{t('sampleDisplay.confirmResizeBody', { count: removedRowCount })}</DialogContentText>
          ) : (
            <Stack spacing={1}>
              {removedRowCount > 0 && (
                <DialogContentText>{t('sampleDisplay.confirmDataLossReplicates', { count: removedRowCount })}</DialogContentText>
              )}
              {deletedColumnsWithData.length > 0 && (
                <DialogContentText>
                  {t('sampleDisplay.confirmDataLossColumns', {
                    count: deletedColumnsWithData.length,
                    names: deletedColumnsWithData.map((col) => col.name).join(', '),
                  })}
                </DialogContentText>
              )}
              {overwrittenVolumeCount > 0 && (
                <DialogContentText>{t('sampleDisplay.confirmDataLossVolumes', { count: overwrittenVolumeCount })}</DialogContentText>
              )}
            </Stack>
          )}
        </DialogContent>
        <DialogActions>
          <Button autoFocus onClick={() => setConfirmApply(false)}>{t('common.back')}</Button>
          <Button variant="contained" color="error" disabled={blocked} onClick={() => apply(true)}>
            {t('sampleDisplay.confirmApply')}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={active && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId}>
        <DialogTitle id={discardTitleId}>{t('sampleDisplay.confirmDiscardTitle')}</DialogTitle>
        <DialogActions>
          <Button onClick={() => setConfirmDiscard(false)}>{t('sampleDisplay.keepEditing')}</Button>
          <Button variant="outlined" color="error" onClick={onClose}>{t('sampleDisplay.discardChanges')}</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
