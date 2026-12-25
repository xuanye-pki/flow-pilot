import { useEffect, useImperativeHandle, useLayoutEffect, useRef, type ClipboardEvent, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import {
  CellApiModule, CellStyleModule, ClientSideRowModelModule, ColumnApiModule, RowDragModule, RowSelectionModule, ScrollApiModule,
  SelectEditorModule, TextEditorModule, RowApiModule,
  type CellEditRequestEvent, type ColDef, type GridApi, type GridReadyEvent, type ICellRendererParams,
} from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import Box from '@mui/material/Box';
import Chip from '@mui/material/Chip';
import Typography from '@mui/material/Typography';
import { useWorkbenchGrid } from '../../../shared/ui/workbenchGridTheme';
import { sipperRowField, sampleSipperValue } from '../domain/methodFluidics';
import { samplerRowField, sampleSamplerValue, type SamplerLayout } from '../domain/methodAutoSampler';
import { SAMPLE_TEMPERATURE } from '../domain/methodTemperature';
import { samplePasteColumns, type SamplePasteAnchor } from '../domain/methodSamplePaste';
import { configurableSampleColumn, displaySampleNumber, projectSampleColumns } from '../domain/sampleTableDisplay';
import { SAMPLE_PATH, sampleConcentrationMissing, samplePreparationValue, sampleGroupId, usesPreparedConcentration, type EffectiveSampleConcentrations, type SampleRow, type SampleTemplate } from '../domain/methodSampleTemplate';

const modules = [
  CellApiModule, CellStyleModule, ClientSideRowModelModule, ColumnApiModule, RowDragModule, RowSelectionModule, ScrollApiModule,
  SelectEditorModule, TextEditorModule, RowApiModule,
];
const defaultColDef: ColDef<SampleRow> = { sortable: false, suppressMovable: true, cellDataType: false, useValueFormatterForExport: false, minWidth: 92, flex: 1 };
const rowSelection = { mode: 'singleRow', checkboxes: false } as const;
const getRowId = ({ data }: { data: SampleRow }) => data.id;
function rowValue(row: SampleRow | undefined, key: string) {
  if (!row) return '';
  if (key === 'weightMg' || key === 'preparationVolumeMl') return row.dissolvedSolid?.[key] ?? '';
  if (key === 'aliquotVolumeMl' || key === 'finalVolumeMl') return row.dissolvedSolid?.dilution?.[key] ?? '';
  const sipperField = sipperRowField(key);
  if (sipperField) return sampleSipperValue(row, sipperField);
  const samplerField = samplerRowField(key);
  if (samplerField) return sampleSamplerValue(row, samplerField);
  if (key === 'cell') return row.cell == null ? '' : String(row.cell);
  return row.values[key] ?? row[key as keyof SampleRow] ?? '';
}

interface MethodSampleGridProps {
  template: SampleTemplate;
  selectedId?: string;
  quantified: boolean;
  factorVisible: boolean;
  sipper?: boolean;
  autoSampler?: SamplerLayout;
  targetTemperature?: number | null;
  cellSlots?: readonly number[];
  fieldErrors: Record<string, string>;
  effectiveConcentrations?: EffectiveSampleConcentrations;
  onSelect?: (rowId: string) => void;
  onInspectColumn: (columnId: string) => void;
  onCellEdit?: (row: SampleRow, field: string, value: string) => void;
  onMove?: (from: SampleRow, to: SampleRow) => void;
  onAnchorChange?: (anchor: SamplePasteAnchor) => void;
  onPaste?: (text: string, anchor: SamplePasteAnchor, stillCurrent?: () => boolean) => boolean;
  pasteFocus?: Required<SamplePasteAnchor>;
  focusEditableCellRef?: Ref<(cell: Required<SamplePasteAnchor>) => void>;
  previewSelectedColumn?: string;
  fillHeight?: boolean;
  registerPendingEdit?: (commit: () => void) => () => void;
  onEditingChange?: (editing: boolean) => void;
}

export function MethodSampleGrid({
  template, selectedId, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper, fieldErrors, onSelect,
  onInspectColumn, onCellEdit, onMove, onAnchorChange, onPaste, pasteFocus, focusEditableCellRef, previewSelectedColumn, fillHeight, registerPendingEdit, onEditingChange, effectiveConcentrations,
}: MethodSampleGridProps) {
  const { t } = useTranslation('methods');
  const gridTheme = useWorkbenchGrid(false);
  const preview = previewSelectedColumn !== undefined;
  const canEdit = !preview && Boolean(onCellEdit);
  const canDrag = !preview && Boolean(onMove);
  const dissolved = usesPreparedConcentration(template);
  const apiRef = useRef<GridApi<SampleRow> | null>(null);
  const editingListener = useRef(onEditingChange);
  const flushing = useRef(false);
  const pasteContext = useRef<{ generation: number; rowId?: string; columnId?: string }>({ generation: 0 });
  const focusedPasteIssue = useRef<Required<SamplePasteAnchor> | undefined>(undefined);
  const groups = new Map<string, string[]>();
  for (const row of template.rows) {
    const id = sampleGroupId(row);
    const members = groups.get(id);
    if (members) members.push(row.id);
    else groups.set(id, [row.id]);
  }

  function syncSelection(api = apiRef.current) {
    if (!api || api.isDestroyed()) return;
    if (!selectedId) {
      api.deselectAll();
      return;
    }
    const node = api.getRowNode(selectedId);
    if (node && !node.isSelected()) node.setSelected(true, true);
  }

  useEffect(() => { syncSelection(); }, [selectedId]); // Row-data events cover additions when the node isn't ready.
  useEffect(() => {
    if (!canEdit && apiRef.current && !apiRef.current.isDestroyed()) apiRef.current.stopEditing(true);
  }, [canEdit]);
  useEffect(() => registerPendingEdit?.(flushEditor), [registerPendingEdit, onCellEdit]);
  useEffect(() => { focusPasteIssue(); }, [pasteFocus]);

  useLayoutEffect(() => {
    editingListener.current = onEditingChange;
    return () => {
      // AG Grid may deliver events after an Activity or section disconnects its layout.
      editingListener.current = undefined;
      onEditingChange?.(false);
    };
  }, [onEditingChange]);

  function syncEditing({ api }: { api: GridApi<SampleRow> }) {
    if (api === apiRef.current && !api.isDestroyed()) {
      pasteContext.current.generation++;
      editingListener.current?.(api.getEditingCells().length > 0);
    }
  }

  useImperativeHandle(focusEditableCellRef, () => ({ rowId, columnId }) => {
    const api = apiRef.current;
    if (!api || api.isDestroyed() || preview || !onCellEdit) return;
    const node = api.getRowNode(rowId);
    const column = api.getColumn(columnId);
    if (node?.rowIndex == null || !column?.isVisible() || !column.isCellEditable(node)) return;
    api.ensureIndexVisible(node.rowIndex, 'middle');
    api.ensureColumnVisible(column);
    api.setFocusedCell(node.rowIndex, column);
  });

  function focusPasteIssue(api = apiRef.current) {
    if (!api || api.isDestroyed() || !pasteFocus || focusedPasteIssue.current === pasteFocus) return;
    const node = api.getRowNode(pasteFocus.rowId);
    if (node?.rowIndex == null) return;
    focusedPasteIssue.current = pasteFocus;
    api.ensureIndexVisible(node.rowIndex, 'middle');
    api.ensureColumnVisible(pasteFocus.columnId);
    api.setFocusedCell(node.rowIndex, pasteFocus.columnId);
  }

  function handlePaste(event: ClipboardEvent<HTMLDivElement>) {
    const api = apiRef.current;
    if (!api || api.isDestroyed() || !onPaste) return;
    const text = event.clipboardData.getData('text/plain');
    if (!text) return;
    const target = event.target instanceof HTMLElement ? event.target : null;
    const inline = !!target?.closest('.ag-cell-inline-editing');
    const control = !!target?.closest('input,textarea,select,[contenteditable="true"]');
    if ((inline || control) && (!inline || !/[\t\r\n]/u.test(text))) return;
    event.preventDefault();
    const cell = api.getFocusedCell();
    const row = cell && !cell.rowPinned ? api.getDisplayedRowAtIndex(cell.rowIndex)?.data : undefined;
    const anchor = { rowId: row?.id, columnId: cell?.column.getColId() };
    const generation = pasteContext.current.generation;
    const stillCurrent = !inline && anchor.rowId && anchor.columnId === 'sampleId' && !flushing.current &&
      !api.getEditingCells().length ? () => {
        if (api !== apiRef.current || api.isDestroyed() || flushing.current ||
            pasteContext.current.generation !== generation || api.getEditingCells().length) return false;
        const target = api.getFocusedCell();
        return !!target && !target.rowPinned && target.column.getColId() === anchor.columnId &&
          api.getDisplayedRowAtIndex(target.rowIndex)?.data?.id === anchor.rowId;
      } : undefined;
    // Rejecting an empty or malformed batch must not clear a pending inline edit.
    if (onPaste(text, anchor, stillCurrent) && inline) api.stopEditing(true);
  }

  function flushEditor() {
    const api = apiRef.current;
    if (!api || api.isDestroyed() || flushing.current || !onCellEdit) return;
    const [cell] = api.getEditingCells();
    if (!cell?.column || cell.rowPinned) return;
    const node = api.getDisplayedRowAtIndex(cell.rowIndex);
    const [editor] = node ? api.getCellEditorInstances({ rowNodes: [node], columns: [cell.column] }) : [];
    if (!node?.data || !editor) return;

    // AG Grid dispatches cellEditRequest asynchronously. Commands that read the draft
    // now must commit the text synchronously and cancel the corresponding grid write.
    flushing.current = true;
    try {
      const oldValue = api.getCellValue({ rowNode: node, colKey: cell.column, from: 'data' });
      const raw = String(editor.getValue() ?? '');
      api.stopEditing(true);
      if (raw !== (oldValue ?? '')) onCellEdit?.(node.data, cell.column.getColId(), raw);
    } finally {
      flushing.current = false;
    }
  }

  function editCell({ data, column, oldValue, newValue }: CellEditRequestEvent<SampleRow>) {
    if (!onCellEdit) return;
    pasteContext.current.generation++;
    const raw = String(newValue ?? '');
    if (raw !== (oldValue ?? '')) onCellEdit(data, column.getColId(), raw);
  }

  const displayById = new Map(template.display?.columns.map((item) => [item.columnId, item]));

  function cell(definition: ReturnType<typeof samplePasteColumns>[number]): ColDef<SampleRow> {
    const { id: key, title, unit, custom, numeric, choices: values, required } = definition;
    const effective = dissolved && key === 'concentration';
    const headerName = effective ? t('sampleGrid.effectiveConcentrationHeader') : title + (unit ? ` (${unit})` : '');
    const choices = values ? [...(required ? [] : ['']), ...values.filter(Boolean)] : undefined;
    const inspectable = preview ? configurableSampleColumn(definition) : custom;
    const field = custom ? `values.${key}` : definition.preparation
      ? !quantified ? `preparationOverrides.${key}` : `dissolvedSolid.${key === 'aliquotVolumeMl' || key === 'finalVolumeMl' ? 'dilution.' : ''}${key}`
      : key;
    const needsConcentration = (row: SampleRow | undefined) =>
      key === 'concentration' && !dissolved && !!row && sampleConcentrationMissing(row);
    return {
      colId: key, headerName, editable: canEdit && !effective,
      headerClass: [inspectable && 'wb-sample-column-heading', previewSelectedColumn === key && 'wb-sample-selected-column'].filter(Boolean).join(' '),
      headerTooltip: inspectable ? preview ? t('sampleGrid.headerTooltipPreview') : t('sampleGrid.headerTooltipInspect') : undefined,
      suppressHeaderKeyboardEvent: inspectable ? ({ event }) => {
        if (event.key !== 'Enter') return false;
        onInspectColumn(key);
        return true;
      } : undefined,
      valueGetter: ({ data }) => {
        if (effective) return data ? effectiveConcentrations?.[data.id] : undefined;
        if (definition.preparation && !quantified) return samplePreparationValue(template, data, key);
        return rowValue(data, key);
      },
      valueFormatter: ({ data, value }) => {
        if (needsConcentration(data)) return t('common.required');
        if (value) return numeric && typeof value === 'string' ? displaySampleNumber(value, displayById.get(key)) : value;
        if (key === 'autoSampler.returnPosition') return definition.sampler?.returns[0] ?? t('common.default');
        return key === SAMPLE_TEMPERATURE || definition.sipper || (definition.sampler && key !== 'autoSampler.position') ? t('common.default') : '—';
      },
      cellEditor: choices ? 'agSelectCellEditor' : 'agTextCellEditor',
      cellEditorParams: choices ? { values: choices } : undefined,
      cellClass: numeric ? 'ag-right-aligned-cell' : undefined,
      cellClassRules: {
        'wb-sample-cell-invalid': ({ data, node }) => needsConcentration(data) || !!fieldErrors[`${SAMPLE_PATH}.rows[${node.rowIndex}].${field}`],
      },
    };
  }

  const definitions = samplePasteColumns(template, quantified, factorVisible, cellSlots, targetTemperature, autoSampler, sipper);
  const sequenceWidth = 66 + 8 * (String(template.rows.length).length - 1);
  const colDefs: ColDef<SampleRow>[] = [
    { colId: 'sequence', headerName: '#', flex: 0, width: sequenceWidth, minWidth: sequenceWidth, rowDrag: canDrag, editable: false,
      valueGetter: ({ node }) => (node?.rowIndex ?? 0) + 1 },
    ...projectSampleColumns(definitions, template.display).map((definition) => {
      const col = cell(definition);
      if (definition.sipper) return { ...col, minWidth: 132 };
      if (definition.sampler) return { ...col, minWidth: definition.id.endsWith('Override') ? 120 : 112 };
      if (definition.id === SAMPLE_TEMPERATURE) return { ...col, minWidth: 136 };
      if (definition.id === 'sampleId') return { ...col, flex: 1.3, minWidth: 138 };
      if (definition.id === 'concentration') return { ...col, minWidth: 120 };
      if (definition.id === 'type') return {
        ...col, minWidth: 116,
        cellRenderer: ({ data, valueFormatted }: ICellRendererParams<SampleRow>) => {
          const members = data && groups.get(sampleGroupId(data));
          const ordinal = data && members ? members.indexOf(data.id) + 1 : 0;
          if (!members || members.length < 2 || ordinal < 1) return valueFormatted;
          return <>{valueFormatted}
            <Typography component="span" variant="caption" color="text.secondary" aria-hidden sx={{ ml: 0.75 }}>
              {ordinal}/{members.length}
            </Typography>
            <Box component="span" sx={{
              position: 'absolute', width: '1px', height: '1px', overflow: 'hidden',
              clipPath: 'inset(50%)', whiteSpace: 'nowrap',
            }}>{t('sampleGrid.replicateSr', { ordinal, total: members.length })}</Box>
          </>;
        },
      };
      if (template.columns.find(({ id }) => id === definition.id)?.kind === 'SampleTag') return {
        ...col,
        cellRenderer: ({ value, valueFormatted }: ICellRendererParams<SampleRow>) =>
          value ? <Chip size="small" variant="outlined" label={value} /> : valueFormatted,
      };
      return col;
    }),
  ];

  return (
    <Box aria-label={preview ? t('sampleGrid.ariaPreview') : t('sampleGrid.ariaTemplate')} onPaste={preview || !onPaste ? undefined : handlePaste} onBlurCapture={(event) => {
      if (event.relatedTarget instanceof Node && !event.currentTarget.contains(event.relatedTarget)) flushEditor();
    }} sx={{
      ...(preview ? { height: '100%' } : fillHeight ? { flex: 1, minHeight: 300 } : { height: 'clamp(280px, 43vh, 520px)' }),
      '& .wb-sample-column-heading': { cursor: 'pointer' },
      '& .wb-sample-selected-column': { bgcolor: 'var(--wb-selection)' },
      '& .wb-sample-cell-invalid': { boxShadow: (theme) => `inset 3px 0 0 ${theme.palette.error.main}` },
    }}>
      <AgGridReact<SampleRow>
        modules={modules} theme={gridTheme} rowData={template.rows} columnDefs={colDefs} defaultColDef={defaultColDef}
        getRowId={getRowId} rowSelection={rowSelection} animateRows={false}
        singleClickEdit={canEdit} readOnlyEdit stopEditingWhenCellsLoseFocus
        overlayNoRowsTemplate={`<span>${t('sampleGrid.emptyOverlay')}</span>`}
        onGridReady={({ api }: GridReadyEvent<SampleRow>) => { apiRef.current = api; syncSelection(api); focusPasteIssue(api); }}
        onRowDataUpdated={({ api }) => { syncSelection(api); focusPasteIssue(api); }}
        onCellEditingStarted={syncEditing}
        onCellEditingStopped={syncEditing}
        onCellEditRequest={editCell}
        onCellFocused={({ api, rowIndex, column }) => {
          const row = rowIndex === null ? undefined : api.getDisplayedRowAtIndex(rowIndex)?.data;
          if (row) {
            const nextColumn = typeof column === 'string' ? column : column?.getColId();
            const current = pasteContext.current;
            if (current.rowId !== row.id || current.columnId !== nextColumn)
              pasteContext.current = { generation: current.generation + 1, rowId: row.id, columnId: nextColumn };
            onAnchorChange?.({ rowId: row.id, columnId: nextColumn });
          }
        }}
        onRowClicked={({ data }) => {
          if (!preview && data) onSelect?.(data.id);
        }}
        onColumnHeaderClicked={({ column }) => {
          if ('getColId' in column) onInspectColumn(column.getColId());
        }}
        onRowDragEnd={({ node, overNode }) => {
          if (canDrag && node.data && overNode?.data) onMove?.(node.data, overNode.data);
        }}
      />
    </Box>
  );
}
