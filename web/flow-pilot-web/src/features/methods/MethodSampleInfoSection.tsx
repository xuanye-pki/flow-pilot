import { useEffect, useId, useLayoutEffect, useRef, useState, type HTMLAttributes, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import { createPortal } from 'react-dom';
import { ArrowDown, ArrowUp, ClipboardPaste, Copy, PanelRight, Plus, Settings2, Trash2, TriangleAlert, X } from 'lucide-react';
import Alert from '@mui/material/Alert';
import Dialog from '@mui/material/Dialog';
import DialogTitle from '@mui/material/DialogTitle';
import DialogContent from '@mui/material/DialogContent';
import DialogActions from '@mui/material/DialogActions';
import Divider from '@mui/material/Divider';
import IconButton from '@mui/material/IconButton';
import Pagination from '@mui/material/Pagination';
import Paper from '@mui/material/Paper';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Chip from '@mui/material/Chip';
import FormControlLabel from '@mui/material/FormControlLabel';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField, { type TextFieldProps } from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { FormNumberInput, resolveNumberDraftError } from '../../shared/ui/form';
import {
  addSampleRow, exceedsReplicateCapacity, changeSampleGroup, changeSampleRole, COLUMN_KINDS, duplicateSampleGroup, editSampleRow, EMPTY_SAMPLE_TEMPLATE, isQuant, isRepeatable,
  countSampleGroups, MAX_SAMPLE_GROUP_COUNT, moveSampleGroup, planSampleGroupResize, removeSampleColumn, removeSampleGroup,
  SAMPLE_PATH, SAMPLE_TYPES, sampleConcentrationMissing, sampleGroupId, sampleRoleRequiresConcentration, usesPreparedConcentration,
  type EffectiveSampleConcentrations,
  type SampleColumn, type SampleRow, type SampleTemplate,
} from './methodSampleTemplate';
import { sipperColumnId, sipperRowColumns, sipperRowField, sampleSipperValue, withSipperRowValue, type SipperSettings } from './methodFluidics';
import { samplerColumnId, samplerRowColumns, samplerRowField, sampleSamplerValue, withSamplerRowValue, type SamplerLayout } from './methodAutoSampler';
import { inheritsTargetTemperature, SAMPLE_TEMPERATURE } from './methodTemperature';
import { MethodSampleGrid } from './MethodSampleGrid';
import { configurableSampleColumn, displaySampleNumber, projectSampleColumns, reconcileSampleTableDisplay } from './sampleTableDisplay';
import { planSamplePaste, samplePasteColumns, SAMPLE_PASTE_MAX_CHARS, type PasteColumn, type SamplePasteAnchor, type SamplePasteIssue } from './methodSamplePaste';

import { resolveMethodIssueTarget, type MethodIssueLocation } from './MethodIssuesInspector';

const DEFAULT_SAMPLE_TAG_NAME = 'Sample Tag';
// Match the server's .NET Trim for name collisions (including U+0085, excluding U+FEFF).
const trimColumnName = (name: string) => name.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, '');

type SampleResizeContext = {
  editSeq: number;
  blockedReason?: string;
  apply: (next: SampleTemplate, base: SampleTemplate | null | undefined, editSeq: number) => boolean;
};

type SampleIdentityPasteRetry = {
  text: string; anchor: SamplePasteAnchor; rowNumber: number; stillCurrent: () => boolean;
};

interface SampleInfoProps {
  value?: SampleTemplate | null;
  sipper?: SipperSettings;
  autoSampler?: SamplerLayout;
  targetTemperature?: number | null;
  cellSlots?: readonly number[];
  methodType: string;
  resize?: SampleResizeContext;
  groupAppend?: { blockedReason?: string; apply: (base: SampleTemplate, selected: SampleRow) => SampleRow | undefined };
  inspectorDock?: { target: HTMLDivElement | null; selected: boolean; open: () => void };
  active?: boolean;
  onOpenFormat?: (initialColumnId?: string) => void;
  formatButtonRef?: Ref<HTMLButtonElement>;
  onChange?: (value: SampleTemplate) => void;
  fieldErrors?: Record<string, string>;
  effectiveConcentrations?: EffectiveSampleConcentrations;
  locate?: MethodIssueLocation;
  registerPendingEdit?: (commit: () => void) => () => void;
  onEditingChange?: (editing: boolean) => void;
}

export function MethodSampleInfoSection({ value, methodType, cellSlots, targetTemperature, autoSampler, sipper, active = true, onChange, onOpenFormat, formatButtonRef, fieldErrors = {}, locate, registerPendingEdit, onEditingChange, resize, groupAppend, inspectorDock, effectiveConcentrations }: SampleInfoProps) {
  const { t } = useTranslation('methods');
  const { rows, columns } = value ?? EMPTY_SAMPLE_TEMPLATE;
  const template = value ?? EMPTY_SAMPLE_TEMPLATE;
  const readOnly = !onChange;
  const quantified = isQuant(methodType);
  const dissolved = quantified && usesPreparedConcentration(template);
  const dilution = quantified && template.preparationMode === 'DissolvedAndDilution';
  const factorVisible = !quantified && methodType !== 'TimeDrive';
  const replicateRoleMethod = !cellSlots && targetTemperature === undefined && !autoSampler && !sipper ? methodType : undefined;
  const ref = useRef<HTMLDivElement>(null);
  const inspectorRef = useRef<HTMLDivElement>(null);
  const focusEditableCellRef = useRef<(cell: Required<SamplePasteAnchor>) => void>(null);
  const inspectorActive = active && (!inspectorDock || (inspectorDock.selected && inspectorDock.target?.isConnected));
  const [rowId, setRowId] = useState<string>();
  const [columnId, setColumnId] = useState<string>();
  const resizeTitleId = useId();
  const sampleCountInputId = useId();
  const sampleCountStatusId = useId();
  const sampleCountInput = useRef<HTMLInputElement>(null);
  const [countDraft, setCountDraft] = useState<string>();
  const [countError, setCountError] = useState<string>();
  const [appendError, setAppendError] = useState(false);
  const [roleChangeError, setRoleChangeError] = useState(false);
  const [resizePending, setResizePending] = useState<{
    base: SampleInfoProps['value'];
    editSeq: number;
    plan: Extract<ReturnType<typeof planSampleGroupResize>, { kind: 'shrink' }>;
  }>();
  const count = resize ? countSampleGroups(template) : 0;
  const canResize = active && !readOnly && !!resize && !resize.blockedReason;
  const canConfirmResize = canResize && !!resizePending && resizePending.base === value && resizePending.editSeq === resize.editSeq;
  const countLiveError = countDraft !== undefined && canResize
    ? resolveNumberDraftError(countDraft, { integer: true, min: 1, max: MAX_SAMPLE_GROUP_COUNT }, { editing: true, visited: false })
    : undefined;
  const countDisplayError = countError ?? resize?.blockedReason ?? countLiveError;
  const countStatusText = countDisplayError ?? (countDraft !== undefined ? t('sampleInfo.countHint') : undefined);
  useLayoutEffect(() => {
    setCountDraft(undefined);
    setCountError(undefined);
    setRoleChangeError(false);
    setResizePending(undefined);
  }, [active, value, resize?.editSeq, resize?.blockedReason]);
  useLayoutEffect(() => { setAppendError(false); }, [active, value, rowId, groupAppend?.blockedReason]);
  const sampleColumns = samplePasteColumns(template, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, !!sipper);
  const displayColumns = projectSampleColumns(sampleColumns, template.display);
  const displayed = new Set(displayColumns.map(({ id }) => id));
  const displayById = new Map(template.display?.columns.map((item) => [item.columnId, item]));
  const [pasteDialog, setPasteDialog] = useState<{ anchor: SamplePasteAnchor; attachmentColumns: string; base: SampleTemplate }>();
  const [pasteDraft, setPasteDraft] = useState('');
  const [pasteReview, setPasteReview] = useState(false);
  const [manualError, setManualError] = useState<string>();
  const [pasteOutcome, setPasteOutcome] =
    useState<{ message: string; issues: SamplePasteIssue[]; fatal?: boolean; retry?: SampleIdentityPasteRetry }>();
  const [issuePage, setIssuePage] = useState(1);
  const [pasteFocus, setPasteFocus] = useState<Required<SamplePasteAnchor>>();
  const clipboardAnchor = useRef<SamplePasteAnchor>({});
  const clipboardSource = useRef<{ text: string; anchor: SamplePasteAnchor } | null>(null);
  const clipboardRequest = useRef<{ template: SampleTemplate } | null>(null);
  const attachmentColumns = JSON.stringify([cellSlots ?? null, targetTemperature !== undefined, autoSampler ?? null, !!sipper]);
  useLayoutEffect(() => () => { clipboardRequest.current = null; }, [active, template, attachmentColumns]);
  useLayoutEffect(() => {
    setPasteOutcome((current) => current?.retry ? { ...current, retry: undefined } : current);
  }, [active, readOnly, methodType, template, attachmentColumns, resize?.editSeq]);
  const selectionIndex = useRef(0);
  const selectedIndex = rows.findIndex((row) => row.id === rowId);
  // Undo can temporarily remove the selected UUID. Show its nearest neighbor without
  // replacing the UUID so Redo restores the original selected row.
  const rowIndex = rowId && selectedIndex === -1 ? Math.min(selectionIndex.current, rows.length - 1) : selectedIndex;
  useEffect(() => { if (selectedIndex >= 0) selectionIndex.current = selectedIndex; }, [selectedIndex]);
  const columnIndex = columns.findIndex((column) => column.id === columnId);
  const row = rowIndex < 0 ? undefined : rows[rowIndex];
  const column = columnIndex < 0 ? undefined : columns[columnIndex];
  const tagNameCollision = column !== undefined && trimColumnName(column.name) === '' && columns.some(
    (item) => item.id !== column.id && trimColumnName(item.name).toLowerCase() === DEFAULT_SAMPLE_TAG_NAME.toLowerCase(),
  );
  const activeRowPath = row ? `${SAMPLE_PATH}.rows[${rowIndex}]` : '';
  const activeColumnPath = column ? `${SAMPLE_PATH}.columns[${columnIndex}]` : '';
  const issueTarget = locate?.target;
  const currentRowIssue = inspectorActive && !readOnly && issueTarget?.kind === 'row'
    && issueTarget.id === rowId && issueTarget.id === row?.id ? issueTarget : undefined;
  const issueGridColumn = currentRowIssue
    ? displayColumns.find((item) => (configurableSampleColumn(item) || item.id === SAMPLE_TEMPERATURE)
      && currentRowIssue.field === (item.custom ? `values.${item.id}` : item.id)
      && !(dissolved && item.id === 'concentration'))
    : undefined;
  const currentIssuePath = currentRowIssue ? `${activeRowPath}.${currentRowIssue.field}` : undefined;
  const hiddenIssueMessage = currentIssuePath && currentIssuePath === locate?.path ? fieldErrors[currentIssuePath] : undefined;
  const hiddenIssueColumn = hiddenIssueMessage && currentRowIssue
    ? sampleColumns.find((item) => (item.custom || item.id === 'description' || item.id === 'comments' || item.id === 'factor')
      && !displayed.has(item.id) && currentRowIssue.field === (item.custom ? `values.${item.id}` : item.id))
    : undefined;
  const hiddenIssueColumnId = hiddenIssueColumn?.id;
  const pendingFocus = useRef<MethodIssueLocation | null>(null);
  const receivedLocate = useRef<MethodIssueLocation | undefined>(undefined);
  const groups = new Map<string, string[]>();
  for (const item of rows) {
    const key = sampleGroupId(item);
    const members = groups.get(key);
    if (members) members.push(item.id);
    else groups.set(key, [item.id]);
  }
  const groupMembers = row ? groups.get(sampleGroupId(row)) ?? [] : [];
  const groupIds = [...groups.keys()];
  const selectedGroupIndex = row ? groupIds.indexOf(sampleGroupId(row)) : -1;
  const badRows = new Set(Object.keys(fieldErrors).flatMap((path) => {
    const index = path.startsWith(SAMPLE_PATH) ? /\.rows\[(\d+)\]/u.exec(path)?.[1] : undefined;
    return index === undefined ? [] : [Number(index)];
  }));

  useEffect(() => {
    if (!inspectorActive || locate === receivedLocate.current) return;
    receivedLocate.current = locate;
    const target = locate?.target ?? (locate && resolveMethodIssueTarget(locate.path, { rows, columns, display: template.display }, undefined));
    pendingFocus.current = locate ? { path: locate.path, target } : null;
    if (target?.kind === 'row') {
      setColumnId(undefined);
      setRowId(target.id);
    } else if (target?.kind === 'column') {
      setRowId(undefined);
      setColumnId(target.id);
    }
  }, [inspectorActive, locate, rows, columns, template.display]);

  useEffect(() => {
    if (!inspectorActive) {
      pendingFocus.current = null;
      return;
    }
    const request = pendingFocus.current;
    if (!request) return;
    const identity = request.target;
    const targetRow = identity?.kind === 'row' ? rows.find((item) => item.id === identity.id) : undefined;
    const targetColumn = identity?.kind === 'column' ? columns.find((item) => item.id === identity.id) : undefined;
    if ((identity?.kind === 'row' && !targetRow) || (identity?.kind === 'column' && !targetColumn)) {
      pendingFocus.current = null;
      ref.current?.focus();
      return;
    }
    if ((targetRow && row?.id !== targetRow.id) || (targetColumn && column?.id !== targetColumn.id)) return;
    const prefix = targetRow ? activeRowPath : targetColumn ? activeColumnPath : '';
    const path = prefix && identity?.field ? `${prefix}.${identity.field}` : request.path;
    pendingFocus.current = null;
    if (
      path === SAMPLE_PATH + '.preparationMode' ||
      identity?.kind === 'displayColumn' ||
      identity?.kind === 'replicates'
    ) {
      const formatButton = ref.current?.querySelector<HTMLElement>('[data-sample-preparation-format]');
      (formatButton ?? ref.current)?.focus();
      return;
    }
    // The hidden field has no DOM target. Keep the operator on the requested row, not its neighbor.
    const focusPath = hiddenIssueColumnId ? `${activeRowPath}.sampleId` : path;
    const target = Array.from(inspectorRef.current?.querySelectorAll<HTMLElement>('[data-sample-field]') ?? [])
      .find((element) => element.dataset.sampleField === focusPath) ?? ref.current;
    target?.focus();
  }, [inspectorActive, locate, rows, columns, row?.id, column?.id, activeRowPath, activeColumnPath, hiddenIssueColumnId]);

  function feedback(path: string) {
    return fieldErrors[path] ? { error: true, helperText: fieldErrors[path] } : {};
  }

  function input(label: string, path: string, props: TextFieldProps) {
    return <TextField
      key={path} size="small" label={label} fullWidth disabled={readOnly}
      {...feedback(path)} {...props}
      slotProps={props.select
        ? { inputLabel: { shrink: true }, select: {
          displayEmpty: true, SelectDisplayProps: { 'data-sample-field': path } as HTMLAttributes<HTMLDivElement>,
        } }
        : { htmlInput: { 'data-sample-field': path } }}
    />;
  }

  function editColumn(update: Partial<SampleColumn>) {
    if (!column) return;
    onChange?.(reconcileSampleTableDisplay({
      ...template, columns: columns.map((item) => item.id === column.id ? { ...item, ...update } : item),
    }));
  }

  function addColumn() {
    const id = crypto.randomUUID();
    const defaultColumn: SampleColumn = { id, name: '', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] };
    onChange?.({ ...template, columns: [...columns, defaultColumn] });
    setRowId(undefined);
    setColumnId(id);
    inspectorDock?.open();
  }

  function addRow() {
    if (exceedsReplicateCapacity(template, methodType)) {
      setCountError(t('sampleInfo.replicateCapacityAdd'));
      return;
    }
    setCountError(undefined);
    const added = addSampleRow(template, methodType);
    onChange?.(added.template);
    setColumnId(undefined);
    setRowId(added.row.id);
  }

  function selectRow(id?: string) {
    setColumnId(undefined);
    setRowId(id);
  }

  function commitSampleCount(raw: string) {
    setCountDraft(undefined);
    setCountError(undefined);
    if (!canResize) return;
    // Reject browser spellings such as a fractional or exponent count instead of interpreting them as a resize.
    const desired = /^[0-9]+$/u.test(raw) ? Number(raw) : NaN;
    const plan = planSampleGroupResize(template, desired, methodType);
    if (plan.kind === 'invalid') setCountError(plan.message);
    else if (plan.kind === 'shrink') setResizePending({ base: value, editSeq: resize.editSeq, plan });
    else if (plan.kind === 'grow' && resize.apply(plan.template, value, resize.editSeq)) selectRow(plan.lastId);
  }

  function confirmSampleResize() {
    if (!canConfirmResize) return;
    const { base, editSeq, plan } = resizePending;
    if (resize.apply(plan.template, base, editSeq) && row && !plan.template.rows.includes(row))
      selectRow(plan.template.rows[Math.min(rowIndex, plan.template.rows.length - 1)]?.id);
    setResizePending(undefined);
  }

  function duplicate() {
    if (!row) return;
    if (exceedsReplicateCapacity(template, methodType, row.type)) {
      setCountError(t('sampleInfo.replicateCapacityDuplicate'));
      return;
    }
    setCountError(undefined);
    const next = duplicateSampleGroup(template, row, methodType);
    if (!next.row) return;
    onChange?.(next.template);
    selectRow(next.row.id);
  }

  function move(from: SampleRow, to: string) {
    const next = moveSampleGroup(template, sampleGroupId(from), to);
    if (next !== template) onChange?.(next);
    selectRow(from.id);
  }

  function remove() {
    if (!row) return;
    const next = removeSampleGroup(template, sampleGroupId(row));
    onChange?.(next.template);
    selectRow(next.row?.id);
  }

  function editRole(row: SampleRow, type: string) {
    const next = changeSampleRole(template, row, type, replicateRoleMethod);
    setRoleChangeError(next === null);
    if (next && next !== template) onChange?.(next);
  }

  function editGridCell(selected: SampleRow, field: string, value: string) {
    const current = rows.find((item) => item.id === selected.id);
    if (!current) return;
    let patch: Partial<SampleRow>;
    const sipperField = sipperRowField(field);
    if (sipperField) {
      if (sipper) onChange?.(editSampleRow(template, current, { sipper: withSipperRowValue(current, sipperField, value) }));
      return;
    }
    const samplerField = samplerRowField(field);
    if (samplerField) {
      if (!autoSampler) return;
      if (samplerField === 'position' && !autoSampler.positions.includes(value)) return;
      if (samplerField === 'returnPosition' && value && !autoSampler.returns.includes(value)) return;
      onChange?.(editSampleRow(template, current, { autoSampler: withSamplerRowValue(current, samplerField, value) }));
      return;
    }
    switch (field) {
      case 'type': editRole(current, value); return;
      case 'sampleId': case 'description': case 'comments': patch = { [field]: value }; break;
      case 'cell':
        if (!cellSlots?.includes(Number(value))) return;
        patch = { cell: Number(value) }; break;
      case SAMPLE_TEMPERATURE:
        if (targetTemperature === undefined) return;
        patch = { targetTemperatureCOverride: inheritsTargetTemperature(value) ? null : value }; break;
      case 'concentration':
        if (dissolved) return;
        patch = { concentration: value || null }; break;
      case 'factor': patch = { factor: value || null }; break;
      default:
        if (!columns.some((column) => column.id === field)) return;
        patch = { values: { ...current.values, [field]: value || null } };
    }
    onChange?.(editSampleRow(template, current, patch));
  }

  const canRetrySampleIdentity = active && !readOnly && methodType === 'Scan' &&
    !cellSlots && targetTemperature === undefined && !autoSampler && !sipper;

  function applyPaste(text: string, anchor: SamplePasteAnchor, retry?: (() => boolean) | 'confirmed') {
    if (!active || !onChange || dissolved) return { changed: false };
    const plan = planSamplePaste(template, text, sampleColumns, anchor, undefined,
      { interpretSampleIdentityAsData: retry === 'confirmed', methodType: replicateRoleMethod });
    if (plan.fatal) {
      const rowNumber = rows.findIndex(({ id }) => id === anchor.rowId) + 1;
      const retryAction = typeof retry === 'function' && canRetrySampleIdentity && !!rowNumber && plan.canRetrySampleIdentityAsData
        ? { text, anchor, rowNumber, stillCurrent: retry } : undefined;
      setPasteOutcome({ message: plan.fatal, issues: [], fatal: true, retry: retryAction });
      return { changed: false, fatal: plan.fatal };
    }
    const changed = plan.template !== template;
    // The command owns all row additions and valid edits in one document-history step.
    if (changed) {
      onChange(plan.template);
      if (plan.lastRowId) selectRow(plan.lastRowId);
    }
    clipboardSource.current = plan.issues.length ? { text, anchor } : null;
    setIssuePage(1);
    setPasteOutcome({
      message: changed ? t('sampleInfo.pasteApplied', { edited: plan.editedCells, added: plan.addedRows }) : t('sampleInfo.pasteNoChanges'),
      issues: plan.issues,
    });
    return { changed };
  }

  function retrySampleIdentity(context: SampleIdentityPasteRetry) {
    if (!canRetrySampleIdentity || pasteOutcome?.retry !== context) return;
    if (!context.stillCurrent()) {
      setPasteOutcome({ message: t('sampleInfo.pasteRetryTargetChanged'), issues: [], fatal: true });
      return;
    }
    applyPaste(context.text, context.anchor, 'confirmed');
  }

  async function pasteFromClipboard() {
    if (!active || !onChange || dissolved) return;
    const request = { template };
    clipboardRequest.current = request;
    const anchor = clipboardAnchor.current;
    let text: string | undefined;
    try { text = await navigator.clipboard?.readText(); } catch { /* Manual entry when the browser denies clipboard read. */ }
    if (clipboardRequest.current !== request) return;
    clipboardRequest.current = null;
    if (text !== undefined) applyPaste(text, anchor);
    else {
      setPasteDraft('');
      setPasteReview(false);
      setManualError(undefined);
      setPasteDialog({ anchor, attachmentColumns, base: template });
    }
  }

  function locatePasteIssue(issue: SamplePasteIssue) {
    if (issue.rowId && issue.columnId && rows.some((entry) => entry.id === issue.rowId)
        && displayColumns.some((column) => column.id === issue.columnId)) {
      selectRow(issue.rowId);
      setPasteFocus({ rowId: issue.rowId, columnId: issue.columnId });
    } else if (clipboardSource.current) {
      setPasteDraft(clipboardSource.current.text);
      setPasteReview(true);
      setManualError(undefined);
      setPasteDialog({ anchor: clipboardSource.current.anchor, attachmentColumns, base: template });
    }
  }

  function tableValue(item: SampleRow, definition: PasteColumn) {
    const key = definition.id;
    if (key === 'cell') return item.cell == null ? '' : String(item.cell);
    if (key === SAMPLE_TEMPERATURE) return item.targetTemperatureCOverride ?? t('common.default');
    const samplerField = samplerRowField(key);
    if (samplerField) return sampleSamplerValue(item, samplerField) || (samplerField === 'returnPosition' ? autoSampler?.returns[0] ?? '' : '');
    const sipperField = sipperRowField(key);
    if (sipperField) return sampleSipperValue(item, sipperField) || t('common.default');
    if (definition.custom) return item.values[key] ?? '';
    const raw = item[key as keyof SampleRow];
    return typeof raw === 'string' ? raw : '';
  }

  function closePasteDialog() {
    setPasteDialog(undefined);
    setPasteDraft('');
    setPasteReview(false);
    setManualError(undefined);
  }

  return (
    <Box ref={ref} tabIndex={-1} aria-label={readOnly ? t('sampleInfo.frozenTitle') : t('sampleInfo.editorLabel')} sx={{ outline: 0 }}>
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1, mb: 1.5 }}>
        <Stack direction="row" sx={{ alignItems: 'baseline', gap: 1 }}>
          <Typography variant="h2">{readOnly ? t('sampleInfo.frozenTitle') : t('sampleInfo.title')}</Typography>
          <Typography variant="caption" color="text.secondary" className="tabular-nums">
            {t('sampleInfo.rowCountMeta', { count: rows.length })}
          </Typography>
        </Stack>
        <Stack direction="row" spacing={1}>
          {!readOnly && inspectorDock && (
            <Button
              variant="outlined"
              color="inherit"
              startIcon={<PanelRight size={14} />}
              onClick={inspectorDock.open}
            >
              {t('sampleInfo.inspector')}
            </Button>
          )}
          {onOpenFormat && (
            <Button
              data-sample-preparation-format
              ref={formatButtonRef}
              variant="outlined"
              color="inherit"
              startIcon={<Settings2 size={14} />}
              onClick={() => onOpenFormat()}
            >
              {t('sampleInfo.formatTable')}
            </Button>
          )}
        </Stack>
      </Stack>
      <Box sx={{
        display: 'grid', alignItems: 'start', gap: 1.5, gridTemplateColumns: 'minmax(0, 1fr)',
        ...(!inspectorDock && { '@media (min-width: 1120px)': { gridTemplateColumns: 'minmax(0, 1fr) minmax(250px, 310px)' } }),
      }}>
        <Stack spacing={1.25} sx={{ minWidth: 0 }}>
          {!readOnly && (
            <Stack spacing={0.5}>
              <Paper
                variant="outlined"
                sx={{
                  p: 1,
                  display: 'flex',
                  flexWrap: 'wrap',
                  alignItems: 'center',
                  gap: 1,
                  borderColor: 'divider',
                }}
              >
                <Stack direction="row" role="group" aria-label={t('sampleInfo.addImportGroup')} spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                  {resize && (
                    <>
                      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center' }}>
                        <Box component="label" htmlFor={sampleCountInputId} className="wb-field-label">
                          {t('sampleInfo.sampleGroupsCount')}
                        </Box>
                        <FormNumberInput
                          id={sampleCountInputId}
                          inputRef={sampleCountInput}
                          integer
                          min={1}
                          max={MAX_SAMPLE_GROUP_COUNT}
                          hideErrorText
                          error={Boolean(countDisplayError)}
                          ariaDescribedBy={countStatusText ? sampleCountStatusId : undefined}
                          value={countDraft ?? String(count)}
                          disabled={!canResize}
                          onValueChange={(raw) => { setCountDraft(raw); setCountError(undefined); }}
                          onBlur={(event) => {
                            if (countDraft === undefined) return;
                            const pane = event.currentTarget.closest('[role="tabpanel"]');
                            if (pane && event.relatedTarget && !pane.contains(event.relatedTarget)) {
                              setCountDraft(undefined); // Moving to another document does not apply a quantity.
                              return;
                            }
                            commitSampleCount(countDraft);
                          }}
                          onKeyDown={(event) => {
                            if (event.key === 'Enter') { event.preventDefault(); sampleCountInput.current?.blur(); }
                            if (event.key === 'Escape') { event.preventDefault(); setCountDraft(undefined); setCountError(undefined); }
                          }}
                          htmlInputProps={countDraft !== undefined ? { 'data-document-shortcuts': 'local' } : undefined}
                          sx={{ width: countDisplayError ? 110 : 68 }}
                        />
                      </Stack>
                      <Divider orientation="vertical" flexItem />
                    </>
                  )}
                  <Button variant="contained" startIcon={<Plus size={14} />} onClick={addRow}>
                    {t('sampleInfo.addSampleRow')}
                  </Button>
                  {groupAppend && (
                    <Button
                      variant="outlined"
                      color="inherit"
                      title={groupAppend.blockedReason ?? t('sampleInfo.addGroupMemberTitle')}
                      disabled={!active || selectedIndex < 0 || row?.type !== 'Sample' || !!groupAppend.blockedReason}
                      onClick={() => {
                        const selected = rows[selectedIndex];
                        if (!active || !selected || selected.type !== 'Sample' || groupAppend.blockedReason) return;
                        const added = groupAppend.apply(template, selected);
                        if (added) selectRow(added.id);
                        else setAppendError(true);
                      }}
                    >
                      {t('sampleInfo.addGroupMember')}
                    </Button>
                  )}
                  <Button variant="outlined" color="inherit" startIcon={<Copy size={13} />} disabled={!row} onClick={duplicate}>
                    {t('common.copy')}
                  </Button>
                  <Button variant="outlined" color="inherit" startIcon={<ClipboardPaste size={13} />} disabled={dissolved} onClick={() => void pasteFromClipboard()}>
                    {t('sampleInfo.pasteButton')}
                  </Button>
                </Stack>
                <Stack direction="row" role="group" aria-label={t('sampleInfo.orderRemoveGroup')} spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                  <Button
                    variant="outlined"
                    color="inherit"
                    aria-label={t('sampleInfo.moveGroupUp')}
                    title={t('sampleInfo.moveGroupUp')}
                    sx={{ minWidth: 32, px: 0.75 }}
                    disabled={!row || selectedGroupIndex < 1}
                    onClick={() => { if (row) move(row, groupIds[selectedGroupIndex - 1]!); }}
                  >
                    <ArrowUp size={14} />
                  </Button>
                  <Button
                    variant="outlined"
                    color="inherit"
                    aria-label={t('sampleInfo.moveGroupDown')}
                    title={t('sampleInfo.moveGroupDown')}
                    sx={{ minWidth: 32, px: 0.75 }}
                    disabled={!row || selectedGroupIndex >= groupIds.length - 1}
                    onClick={() => { if (row) move(row, groupIds[selectedGroupIndex + 1]!); }}
                  >
                    <ArrowDown size={14} />
                  </Button>
                  <Button variant="outlined" color="error" startIcon={<Trash2 size={13} />} disabled={!row} onClick={remove}>
                    {groupMembers.length > 1 ? t('sampleInfo.removeGroup', { count: groupMembers.length }) : t('sampleInfo.removeRow')}
                  </Button>
                </Stack>
                <Stack direction="row" role="group" aria-label={t('sampleInfo.tableSettingsGroup')} spacing={0.75} sx={{ alignItems: 'center', ml: 'auto' }}>
                  <Button variant="outlined" color="inherit" startIcon={<Plus size={13} />} onClick={addColumn}>
                    {t('sampleInfo.addCustomColumn')}
                  </Button>
                </Stack>
              </Paper>
              {countStatusText && (
                <Typography
                  id={sampleCountStatusId}
                  variant="caption"
                  role={countError || countLiveError ? 'alert' : undefined}
                  color={countError || countLiveError ? 'error' : 'text.secondary'}
                >
                  {countStatusText}
                </Typography>
              )}
            </Stack>
          )}
          {roleChangeError && <Alert severity="warning">{t('sampleInfo.roleChangeError')}</Alert>}
          {appendError && <Alert severity="warning">{t('sampleInfo.appendError')}</Alert>}
          {dissolved && <Typography variant="caption" color="text.secondary">
            {t('sampleInfo.dissolvedHint')}
          </Typography>}
          {rows.length > 2_000 && (
            <Stack role="status" direction="row" sx={{
              alignItems: 'center', gap: 1, px: 'var(--wb-inset)', py: 0.75,
              bgcolor: 'var(--wb-warning-bg)', color: 'var(--wb-warning)', borderRadius: 'var(--wb-radius)',
            }}>
              <TriangleAlert size={16} aria-hidden="true" />
              <Typography variant="body2">
                {t('sampleInfo.largeTableWarning', { count: rows.length.toLocaleString('en-US') })}
              </Typography>
            </Stack>
          )}
          {!readOnly && pasteOutcome && (
            <Alert severity={pasteOutcome.fatal ? 'error' : pasteOutcome.issues.length ? 'warning' : 'info'}
              onClose={() => { setPasteOutcome(undefined); clipboardSource.current = null; }}>
              {pasteOutcome.message}
              {pasteOutcome.retry && <Stack sx={{ alignItems: "flex-start" }}>
                <Button size="small" color="inherit" onClick={() => retrySampleIdentity(pasteOutcome.retry!)}>
                  {t('sampleInfo.pasteRetryIdentity', { row: pasteOutcome.retry.rowNumber })}
                </Button>
              </Stack>}
              {pasteOutcome.issues.length > 0 && t('sampleInfo.pasteSkipped', { count: pasteOutcome.issues.length })}
              {pasteOutcome.issues.length > 0 && (
                <Stack sx={{ alignItems: 'flex-start' }}>
                  {pasteOutcome.issues.slice((issuePage - 1) * 20, issuePage * 20).map((error, index) => (
                    <Button key={index} size="small" color="inherit" onClick={() => locatePasteIssue(error)}
                      disabled={!error.rowId && !clipboardSource.current} sx={{ textAlign: 'start' }}>
                      {t('sampleInfo.pasteIssueItem', { row: error.sourceRow, label: error.label, reason: error.reason })}
                    </Button>
                  ))}
                  {pasteOutcome.issues.length > 20 && <Pagination size="small" page={issuePage}
                    count={Math.ceil(pasteOutcome.issues.length / 20)} onChange={(_, page) => setIssuePage(page)} />}
                </Stack>
              )}
            </Alert>
          )}
          {!readOnly ? <MethodSampleGrid template={template} selectedId={row?.id} quantified={quantified}
            effectiveConcentrations={effectiveConcentrations} factorVisible={factorVisible} cellSlots={cellSlots} targetTemperature={targetTemperature} autoSampler={autoSampler} sipper={!!sipper} fieldErrors={fieldErrors} registerPendingEdit={registerPendingEdit}
            onEditingChange={active ? onEditingChange : undefined}
            onSelect={selectRow}
            onInspectColumn={(id) => {
              if (columns.some((item) => item.id === id)) {
                setRowId(undefined);
                setColumnId(id);
                inspectorDock?.open();
              }
            }}
            focusEditableCellRef={focusEditableCellRef}
            onCellEdit={editGridCell} onMove={(from, to) => move(from, sampleGroupId(to))}
            onAnchorChange={(anchor) => { clipboardAnchor.current = anchor; }}
            onPaste={dissolved ? undefined : (text, anchor, stillCurrent) => applyPaste(text, anchor, stillCurrent).changed} pasteFocus={pasteFocus} />
            : <TableContainer sx={{ border: '1px solid var(--wb-rule)' }}>
            <Table size="small" aria-label={t('sampleInfo.readOnlyTableLabel')} sx={{ '& td, & th': { whiteSpace: 'nowrap' } }}>
              <TableHead sx={{ bgcolor: 'var(--wb-subtle)' }}>
                <TableRow>
                  <TableCell>{t('sampleInfo.sequenceHeader')}</TableCell>
                  {displayColumns.map((field) => (
                    <TableCell key={field.id}>
                      {field.custom
                        ? <Button size="small" variant="text" aria-pressed={columnId === field.id}
                          onClick={() => { setRowId(undefined); setColumnId(field.id); }}>
                          {field.title}{field.unit ? ` (${field.unit})` : ''}
                        </Button>
                        : <>{field.title}{field.unit ? ` (${field.unit})` : ''}</>}
                    </TableCell>
                  ))}
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.map((item, i) => {
                  const siblings = groups.get(sampleGroupId(item))!;
                  return (
                    <TableRow key={item.id} selected={rowId === item.id} hover
                      onClick={() => { setColumnId(undefined); setRowId(item.id); }} sx={{ cursor: 'pointer' }}>
                      <TableCell>{i + 1}</TableCell>
                      {displayColumns.map((field) => {
                        const raw = tableValue(item, field);
                        const shown = field.numeric ? displaySampleNumber(raw, displayById.get(field.id)) : raw;
                        return <TableCell key={field.id}>
                          {field.id === 'sampleId' ? <>
                            <Button size="small" variant="text" aria-label={t('sampleInfo.inspectRowLabel', { index: i + 1, name: item.sampleId || t('common.unnamedSample') })}
                              aria-pressed={rowId === item.id} color={badRows.has(i) ? 'error' : 'primary'}>
                              {item.sampleId || t('common.unnamedSample')}
                            </Button>
                            {siblings.length > 1 && <Typography variant="caption" color="text.secondary">
                              {siblings.indexOf(item.id) + 1}/{siblings.length}
                            </Typography>}
                          </> : field.id === 'concentration' && dissolved
                            ? displaySampleNumber(effectiveConcentrations?.[item.id] ?? '—', displayById.get(field.id))
                            : field.id === 'concentration' && sampleConcentrationMissing(item)
                            ? <Typography component="span" color="error.main">{t('common.required')}</Typography>
                            : columns.find((column) => column.id === field.id)?.kind === 'SampleTag' && raw
                            ? <Chip size="small" variant="outlined" label={raw} /> : shown || '—'}
                        </TableCell>;
                      })}
                    </TableRow>
                  );
                })}
                {!rows.length && <TableRow><TableCell colSpan={1 + displayColumns.length} sx={{ py: 3, color: 'text.secondary' }}>
                  {t('sampleInfo.emptyRows')}
                </TableCell></TableRow>}
              </TableBody>
            </Table>
          </TableContainer>}
        </Stack>
        <SampleInspectorSurface ref={inspectorRef} dock={inspectorDock}>
          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
            <Typography variant="subtitle2">{row ? t('sampleInfo.selectedSample') : column ? t('sampleInfo.customColumn') : t('sampleInfo.sampleInspector')}</Typography>
            {row && issueGridColumn && <Button size="small"
              onClick={() => focusEditableCellRef.current?.({ rowId: row.id, columnId: issueGridColumn.id })}>
              {t('sampleInfo.locateInTable')}
            </Button>}
          </Stack>
          {row && <>
            {hiddenIssueColumn && <Alert severity="warning">
              {t('sampleInfo.hiddenColumnNotice', { title: hiddenIssueColumn.title, message: hiddenIssueMessage })}
              {onOpenFormat && <Button size="small" color="inherit" sx={{ mt: 0.5, display: 'block', textAlign: 'start' }}
                onClick={() => onOpenFormat(hiddenIssueColumn.id)}>{t('sampleInfo.viewInFormatTable')}</Button>}
            </Alert>}
            {input(t('sampleInfo.sampleId'), `${activeRowPath}.sampleId`, { required: true, value: row.sampleId,
              onChange: (e) => onChange?.(editSampleRow(template, row, { sampleId: e.target.value })) })}
            {input(t('sampleInfo.sampleType'), `${activeRowPath}.type`, { select: true, value: row.type,
              onChange: (e) => editRole(row, e.target.value),
              children: SAMPLE_TYPES.map((type) => <MenuItem key={type} value={type}>{type}</MenuItem>) })}
            {isRepeatable(row.type) && input(t('sampleInfo.replicateGroup'), `${activeRowPath}.groupId`, {
              select: true, value: groupMembers.length > 1 ? sampleGroupId(row) : '',
              onChange: (e) => onChange?.(changeSampleGroup(template, row, rows.find((item) => sampleGroupId(item) === e.target.value))),
              children: [
                <MenuItem key="single" value="">{t('sampleInfo.standaloneSample')}</MenuItem>,
                ...Array.from(new Map(rows.filter((item) => item.type === row.type &&
                  (item.id !== row.id || groupMembers.length > 1)).map((item) => [sampleGroupId(item), item])).entries())
                  .map(([id, item]) => <MenuItem key={id} value={id}>{item.sampleId}</MenuItem>),
              ],
            })}
            {displayed.has('description') && input(t('sampleInfo.description'), `${activeRowPath}.description`, { value: row.description ?? '',
              onChange: (e) => onChange?.(editSampleRow(template, row, { description: e.target.value })) })}
            {quantified && (!dissolved || fieldErrors[`${activeRowPath}.concentration`]) && input(t(dissolved ? 'sampleInfo.manualConcentrationPreserved' : 'sampleInfo.concentration'), `${activeRowPath}.concentration`, {
              required: sampleRoleRequiresConcentration(row.type), value: row.concentration ?? '',
              onChange: (e) => onChange?.(editSampleRow(template, row, { concentration: e.target.value || null })),
            })}
            {quantified && (['weightMg', 'preparationVolumeMl'] as const).map(field => {
              const path = activeRowPath + '.dissolvedSolid.' + field;
              if (!dissolved && !fieldErrors[path]) return null;
              return input(t(field === 'weightMg' ? 'sampleInfo.weightMg' : 'sampleInfo.preparationVolumeMl'), path, {
                required: dissolved && sampleRoleRequiresConcentration(row.type), value: row.dissolvedSolid?.[field] ?? '',
                onChange: event => onChange?.(editSampleRow(template, row, {
                  dissolvedSolid: { weightMg: null, preparationVolumeMl: null, ...row.dissolvedSolid, [field]: event.target.value },
                })),
              });
            })}
            {quantified && (['aliquotVolumeMl', 'finalVolumeMl'] as const).map(field => {
              const path = activeRowPath + '.dissolvedSolid.dilution.' + field;
              if (!dilution && !fieldErrors[path]) return null;
              return input(t(field === 'aliquotVolumeMl' ? 'sampleInfo.aliquotVolumeMl' : 'sampleInfo.finalVolumeMl'), path, {
                required: dilution && sampleRoleRequiresConcentration(row.type), value: row.dissolvedSolid?.dilution?.[field] ?? '',
                onChange: event => onChange?.(editSampleRow(template, row, {
                  dissolvedSolid: {
                    weightMg: null, preparationVolumeMl: null, ...row.dissolvedSolid,
                    dilution: { aliquotVolumeMl: null, finalVolumeMl: null, ...row.dissolvedSolid?.dilution, [field]: event.target.value },
                  },
                })),
              });
            })}
            {dissolved && <Typography variant="body2" color="text.secondary">
              {t('sampleInfo.effectiveConcentration', { value: effectiveConcentrations?.[row.id] ?? '—' })}
            </Typography>}
            {displayed.has('factor') && input(t('sampleInfo.factor'), `${activeRowPath}.factor`, { value: row.factor ?? '',
              onChange: (e) => onChange?.(editSampleRow(template, row, { factor: e.target.value || null })) })}
            {cellSlots && input(t('sampleInfo.cellSlot'), `${activeRowPath}.cell`, {
              select: true, required: true, value: String(row.cell ?? ''),
              onChange: (event) => editGridCell(row, 'cell', event.target.value),
              children: [
                ...(row.cell != null && cellSlots.includes(row.cell) ? []
                  : [<MenuItem key="invalid" value={String(row.cell ?? '')} disabled>{row.cell ?? '—'}</MenuItem>]),
                ...cellSlots.map((slot) => <MenuItem key={slot} value={String(slot)}>{slot}</MenuItem>),
              ],
            })}
            {targetTemperature !== undefined && input(t('sampleInfo.targetTemperature'), `${activeRowPath}.${SAMPLE_TEMPERATURE}`, {
              value: row.targetTemperatureCOverride ?? '', placeholder: targetTemperature === null ? t('common.default') : t('sampleInfo.defaultWithValue', { value: targetTemperature, unit: '°C' }),
              onChange: (event) => editGridCell(row, SAMPLE_TEMPERATURE, event.target.value),
            })}
            {autoSampler && samplerRowColumns.map((column) => {
              const { field, title } = column;
              const saved = sampleSamplerValue(row, field);
              const choices = field === 'position' ? autoSampler.positions : field === 'returnPosition' ? autoSampler.returns : undefined;
              return input(title + ('unit' in column ? ` (${column.unit})` : ''), `${activeRowPath}.${samplerColumnId(field)}`, {
                ...(choices ? {
                  select: true, required: field === 'position', children: [
                    ...(field === 'returnPosition' ? [<MenuItem key="" value="">{t('common.default')} · {autoSampler.returns[0]}</MenuItem>] : []),
                    ...(saved && !choices.includes(saved) ? [<MenuItem key={saved} value={saved} disabled>{saved}{t('sampleInfo.invalidSuffix')}</MenuItem>] : []),
                    ...choices.map((choice) => <MenuItem key={choice} value={choice}>{choice}</MenuItem>),
                  ],
                } : { placeholder: t('common.default') }),
                value: saved, onChange: (event) => editGridCell(row, samplerColumnId(field), event.target.value),
              });
            })}
            {sipper && sipperRowColumns.map(({ field, title, methodField }) => input(title + ' (s)', `${activeRowPath}.${sipperColumnId(field)}`, {
              value: sampleSipperValue(row, field), placeholder: sipper[methodField] == null ? t('common.default') : t('sampleInfo.defaultWithValue', { value: sipper[methodField], unit: 's' }),
              onChange: (event) => editGridCell(row, sipperColumnId(field), event.target.value),
            }))}
            {displayed.has('comments') && input(t('sampleInfo.comments'), `${activeRowPath}.comments`, { value: row.comments ?? '',
              onChange: (e) => onChange?.(editSampleRow(template, row, { comments: e.target.value })) })}
            {columns.map((field, i) => displayed.has(field.id) && input(field.name || t('common.unnamedColumn', { index: i + 1 }), `${activeRowPath}.values.${field.id}`, {
              required: field.required, value: row.values[field.id] ?? '', select: field.fieldType === 'Enum',
              onChange: (e) => onChange?.(editSampleRow(template, row, { values: { ...row.values, [field.id]: e.target.value || null } })),
              children: field.fieldType === 'Enum' ? [
                <MenuItem key="none" value="">{t('sampleInfo.emptyChoice')}</MenuItem>,
                ...Array.from(new Set([...field.choices.filter(Boolean), ...(row.values[field.id] ? [row.values[field.id]!] : [])]))
                  .map((choice) => <MenuItem key={choice} value={choice}>{choice}</MenuItem>),
              ] : undefined,
            }))}
          </>}
          {column && <>
            {input(t('sampleInfo.columnName'), `${activeColumnPath}.name`, {
              required: true, value: column.name, onChange: (e) => editColumn({ name: e.target.value }),
              ...(column.kind === 'SampleTag' && tagNameCollision && !fieldErrors[`${activeColumnPath}.name`]
                ? { helperText: t('sampleInfo.sampleTagCollision') } : {}),
            })}
            {input(t('sampleInfo.columnKind'), `${activeColumnPath}.kind`, {
              select: true, value: column.kind,
              onChange: (e) => {
                const kind = e.target.value;
                editColumn({
                  kind, fieldType: kind === 'DataEntry' ? 'Text' : 'Enum',
                  choices: kind === 'DataEntry' ? [] : column.choices,
                  ...(kind === 'SampleTag' && column.kind !== 'SampleTag' && !trimColumnName(column.name) && !tagNameCollision
                    ? { name: DEFAULT_SAMPLE_TAG_NAME } : {}),
                });
              },
              children: COLUMN_KINDS.map((kind) => <MenuItem key={kind.value} value={kind.value}
                disabled={kind.value === 'SampleTag' && columns.some((item) => item.id !== column.id && item.kind === 'SampleTag')}>
                {kind.label}
              </MenuItem>),
            })}
            {column.kind === 'DataEntry' && input(t('sampleInfo.fieldType'), `${activeColumnPath}.fieldType`, {
              select: true, value: column.fieldType, onChange: (e) => editColumn({ fieldType: e.target.value }),
              children: [<MenuItem key="Text" value="Text">{t('sampleInfo.fieldText')}</MenuItem>, <MenuItem key="Number" value="Number">{t('sampleInfo.fieldNumber')}</MenuItem>],
            })}
            {column.fieldType === 'Enum' && input(t('sampleInfo.choicesLabel'), `${activeColumnPath}.choices`, {
              multiline: true, minRows: 2, value: column.choices.join('\n'),
              onChange: (e) => editColumn({ choices: e.target.value ? e.target.value.split(/\r?\n/u) : [] }),
              onBlur: () => {
                const choices = column.choices.map((choice) => choice.trim()).filter(Boolean);
                if (choices.join('\n') !== column.choices.join('\n')) editColumn({ choices });
              },
            })}
            {input(t('sampleInfo.unit'), `${activeColumnPath}.unit`, { value: column.unit ?? '', onChange: (e) => editColumn({ unit: e.target.value || null }) })}
            <FormControlLabel label={t('sampleInfo.required')} control={<Checkbox size="small" disabled={readOnly} checked={column.required ?? false}
              onChange={(e) => editColumn({ required: e.target.checked })} />} />
            {!readOnly && <Box><Button size="small" color="error" onClick={() => {
              onChange?.(reconcileSampleTableDisplay(removeSampleColumn(template, column.id)));
              setColumnId(undefined);
            }}>{t('sampleInfo.removeColumn')}</Button></Box>}
          </>}
          {!row && !column && <Typography variant="body2" color="text.secondary">{t('sampleInfo.inspectorEmpty')}</Typography>}
        </SampleInspectorSurface>
      </Box>
      <Dialog open={!!canConfirmResize} onClose={() => setResizePending(undefined)}
        aria-labelledby={resizeTitleId} maxWidth="xs" fullWidth
        slotProps={{ transition: { onExited: () => { if (canResize) sampleCountInput.current?.focus(); } } }}>
        <DialogTitle id={resizeTitleId} sx={{ py: 1.25, px: 2, borderBottom: '1px solid var(--wb-rule)' }}>
          <Typography variant="h3" component="span">{t('sampleInfo.resizeDialogTitle')}</Typography>
        </DialogTitle>
        <DialogContent sx={{ p: 2, display: 'flex', flexDirection: 'column', gap: 0.75 }}>
          <Typography variant="body2">{t('sampleInfo.resizeDialogBody', { groups: resizePending?.plan.removedGroups, rows: resizePending?.plan.removedRows })}</Typography>
          <Typography variant="caption" color="text.secondary">{t('sampleInfo.resizeDialogHint')}</Typography>
        </DialogContent>
        <DialogActions sx={{ px: 2, py: 1.25, borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
          <Button variant="outlined" color="inherit" onClick={() => setResizePending(undefined)} autoFocus>{t('common.cancel')}</Button>
          <Button onClick={confirmSampleResize} disabled={!canConfirmResize} color="error" variant="contained">{t('sampleInfo.removeGroups')}</Button>
        </DialogActions>
      </Dialog>
      <Dialog open={active && !!pasteDialog} onClose={closePasteDialog} aria-labelledby="sample-paste-title" maxWidth="sm" fullWidth>
        <DialogTitle id="sample-paste-title" sx={{ py: 1.5, px: 2.5, display: 'flex', alignItems: 'center', justifyContent: 'space-between', borderBottom: '1px solid', borderColor: 'divider' }}>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
            <ClipboardPaste size={16} style={{ color: 'var(--wb-accent)' }} aria-hidden="true" />
            <Typography variant="h6" component="span">{t(pasteReview ? 'sampleInfo.pasteDialogReviewTitle' : 'sampleInfo.pasteDialogTitle')}</Typography>
          </Stack>
          <IconButton onClick={closePasteDialog} aria-label={t('common.close')}>
            <X size={16} />
          </IconButton>
        </DialogTitle>
        <Box component="form" onSubmit={(event) => {
          event.preventDefault();
          if (!pasteDialog || pasteReview || !pasteDraft.trim()) return;
          if (pasteDialog.attachmentColumns !== attachmentColumns) {
            setManualError(t('sampleInfo.pasteSlotsChanged'));
            return;
          }
          if (pasteDialog.base !== template) {
            setManualError(t('sampleInfo.pasteTableChanged'));
            return;
          }
          const outcome = applyPaste(pasteDraft, pasteDialog.anchor);
          if (outcome.fatal) setManualError(outcome.fatal);
          else closePasteDialog();
        }}>
          <DialogContent sx={{ p: 2.5 }}>
            {manualError && <Alert severity="error" sx={{ mb: 1 }}>{manualError}</Alert>}
            {pasteReview && <Alert severity="info" sx={{ mb: 1 }}>
              {t('sampleInfo.pasteReviewNotice')}
            </Alert>}
            <TextField label={t('sampleInfo.pasteInputLabel')} multiline minRows={6} fullWidth autoFocus
              value={pasteDraft} onChange={(event) => { setPasteDraft(event.target.value); setManualError(undefined); }}
              slotProps={{ input: { readOnly: pasteReview }, htmlInput: { maxLength: SAMPLE_PASTE_MAX_CHARS + 1 } }} />
          </DialogContent>
          <DialogActions sx={{ px: 2.5, py: 1.5, borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
            <Button variant="outlined" color="inherit" onClick={closePasteDialog}>{t(pasteReview ? 'common.close' : 'common.cancel')}</Button>
            {!pasteReview && <Button type="submit" variant="contained" disabled={!pasteDraft.trim()}>{t('sampleInfo.pasteSubmit')}</Button>}
          </DialogActions>
        </Box>
      </Dialog>
    </Box>
  );
}

// Keep editing and selection in the section while mounting the fields in its own document's dock.
function SampleInspectorSurface({ dock, ref, children }: {
  dock?: SampleInfoProps['inspectorDock']; ref: Ref<HTMLDivElement>; children: ReactNode;
}) {
  const { t } = useTranslation('methods');
  if (dock) return dock.target ? createPortal(<Stack ref={ref} spacing={1.5}>{children}</Stack>, dock.target) : null;
  return <Stack ref={ref} component="aside" aria-label={t('sampleInfo.sampleInspector')} spacing={1.5}
    sx={{ p: 1.25, border: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>{children}</Stack>;
}
