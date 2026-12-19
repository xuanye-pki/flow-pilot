import { useEffect, useRef } from 'react';
import {
  CellStyleModule, ClientSideRowModelModule, RowDragModule, RowSelectionModule,
  SelectEditorModule, TextEditorModule, RowApiModule,
  type CellEditRequestEvent, type ColDef, type GridApi, type GridReadyEvent, type ICellRendererParams,
} from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import Box from '@mui/material/Box';
import Chip from '@mui/material/Chip';
import Typography from '@mui/material/Typography';
import { useWorkbenchGrid } from '../../shared/ui/workbenchGridTheme';
import { SAMPLE_PATH, SAMPLE_TYPES, sampleGroupId, type SampleRow, type SampleTemplate } from './methodSampleTemplate';

const modules = [
  CellStyleModule, ClientSideRowModelModule, RowDragModule, RowSelectionModule,
  SelectEditorModule, TextEditorModule, RowApiModule,
];
const defaultColDef: ColDef<SampleRow> = { sortable: false, suppressMovable: true, cellDataType: false, editable: true, minWidth: 92, flex: 1 };
const rowSelection = { mode: 'singleRow', checkboxes: false } as const;
const getRowId = ({ data }: { data: SampleRow }) => data.id;
function rowValue(row: SampleRow | undefined, key: string) {
  if (!row) return '';
  return row.values[key] ?? row[key as keyof SampleRow] ?? '';
}

interface MethodSampleGridProps {
  template: SampleTemplate;
  selectedId?: string;
  quantified: boolean;
  factorVisible: boolean;
  fieldErrors: Record<string, string>;
  onSelect: (rowId: string) => void;
  onInspectColumn: (columnId: string) => void;
  onCellEdit: (row: SampleRow, field: string, value: string) => void;
  onMove: (from: SampleRow, to: SampleRow) => void;
  registerPendingEdit?: (commit: () => void) => () => void;
}

export function MethodSampleGrid({
  template, selectedId, quantified, factorVisible, fieldErrors, onSelect,
  onInspectColumn, onCellEdit, onMove, registerPendingEdit,
}: MethodSampleGridProps) {
  const gridTheme = useWorkbenchGrid(false);
  const apiRef = useRef<GridApi<SampleRow> | null>(null);
  const flushing = useRef(false);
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
  useEffect(() => registerPendingEdit?.(flushEditor), [registerPendingEdit, onCellEdit]);

  function flushEditor() {
    const api = apiRef.current;
    if (!api || api.isDestroyed() || flushing.current) return;
    const [cell] = api.getEditingCells();
    if (!cell?.column || cell.rowPinned) return;
    const node = api.getDisplayedRowAtIndex(cell.rowIndex);
    const [editor] = node ? api.getCellEditorInstances({ rowNodes: [node], columns: [cell.column] }) : [];
    if (!node?.data || !editor) return;

    // AG Grid dispatches cellEditRequest asynchronously. Commands that read the draft
    // now must commit the text synchronously and cancel the corresponding grid write.
    flushing.current = true;
    try {
      const oldValue = rowValue(node.data, cell.column.getColId());
      const raw = String(editor.getValue() ?? '');
      api.stopEditing(true);
      if (raw !== (oldValue ?? '')) onCellEdit(node.data, cell.column.getColId(), raw);
    } finally {
      flushing.current = false;
    }
  }

  function editCell({ data, column, oldValue, newValue }: CellEditRequestEvent<SampleRow>) {
    const raw = String(newValue ?? '');
    if (raw !== (oldValue ?? '')) onCellEdit(data, column.getColId(), raw);
  }

  function cell(key: string, headerName: string, numeric = false): ColDef<SampleRow> {
    const custom = template.columns.find((column) => column.id === key);
    const choices = key === 'type' ? [...SAMPLE_TYPES]
      : custom?.fieldType === 'Enum' ? ['', ...custom.choices.filter(Boolean)] : undefined;
    return {
      colId: key, headerName, headerClass: custom ? 'wb-sample-column-heading' : undefined,
      headerTooltip: custom ? '选择列标题可查看定义' : undefined,
      suppressHeaderKeyboardEvent: custom ? ({ event }) => {
        if (event.key !== 'Enter') return false;
        onInspectColumn(key);
        return true;
      } : undefined,
      valueGetter: ({ data }) => rowValue(data, key),
      valueFormatter: ({ value }) => value || '—',
      cellEditor: choices ? 'agSelectCellEditor' : 'agTextCellEditor',
      cellEditorParams: choices ? { values: choices } : undefined,
      cellClass: numeric ? 'ag-right-aligned-cell' : undefined,
      cellClassRules: {
        'wb-sample-cell-invalid': ({ node }) => !!fieldErrors[`${SAMPLE_PATH}.rows[${node.rowIndex}].${custom ? `values.${key}` : key}`],
      },
    };
  }

  const colDefs: ColDef<SampleRow>[] = [
    { colId: 'sequence', headerName: '#', flex: 0, width: 66, minWidth: 66, rowDrag: true, editable: false,
      valueGetter: ({ node }) => (node?.rowIndex ?? 0) + 1 },
    { ...cell('sampleId', '样品名称'), flex: 1.3, minWidth: 138,
      cellRenderer: ({ data, valueFormatted }: ICellRendererParams<SampleRow>) => {
        const members = data && groups.get(sampleGroupId(data));
        return <>{valueFormatted}{members && members.length > 1 &&
          <Typography component="span" variant="caption" color="text.secondary" sx={{ ml: 0.75 }}>
            {members.indexOf(data!.id) + 1}/{members.length}
          </Typography>}</>;
      } },
    cell('type', '类型'), cell('description', '说明'),
    ...(quantified ? [cell('concentration', '浓度', true)] : []),
    ...(factorVisible ? [cell('factor', '因子', true)] : []),
    cell('comments', '备注'),
    ...template.columns.map((column, index) => ({
      ...cell(column.id, `${column.name || `未命名列 ${index + 1}`}${column.unit ? ` (${column.unit})` : ''}`, column.fieldType === 'Number'),
      cellRenderer: column.kind === 'SampleTag' ? ({ value, valueFormatted }: ICellRendererParams<SampleRow>) =>
        value ? <Chip size="small" variant="outlined" label={value} /> : valueFormatted : undefined,
    })),
  ];

  return (
    <Box aria-label="方法样品模板" onBlurCapture={(event) => {
      if (event.relatedTarget instanceof Node && !event.currentTarget.contains(event.relatedTarget)) flushEditor();
    }} sx={{
      height: 'clamp(280px, 43vh, 520px)',
      '& .wb-sample-column-heading': { cursor: 'pointer' },
      '& .wb-sample-cell-invalid': { boxShadow: (theme) => `inset 3px 0 0 ${theme.palette.error.main}` },
    }}>
      <AgGridReact<SampleRow>
        modules={modules} theme={gridTheme} rowData={template.rows} columnDefs={colDefs} defaultColDef={defaultColDef}
        getRowId={getRowId} rowSelection={rowSelection} animateRows={false}
        singleClickEdit readOnlyEdit stopEditingWhenCellsLoseFocus
        overlayNoRowsTemplate="<span>暂无默认样品行。可仅定义输入列，在运行时录入样品。</span>"
        onGridReady={({ api }: GridReadyEvent<SampleRow>) => { apiRef.current = api; syncSelection(api); }}
        onRowDataUpdated={({ api }) => syncSelection(api)}
        onCellEditRequest={editCell}
        onCellFocused={({ api, rowIndex }) => {
          const row = rowIndex === null ? undefined : api.getDisplayedRowAtIndex(rowIndex)?.data;
          if (row) onSelect(row.id);
        }}
        onColumnHeaderClicked={({ column }) => {
          if ('getColId' in column) onInspectColumn(column.getColId());
        }}
        onRowDragEnd={({ node, overNode }) => {
          if (node.data && overNode?.data) onMove(node.data, overNode.data);
        }}
      />
    </Box>
  );
}
