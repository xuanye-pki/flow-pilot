import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  CellStyleModule, ClientSideRowModelModule, RenderApiModule, RowApiModule, RowSelectionModule, ScrollApiModule, type ColDef, type GridApi, type ICellRendererParams, type IHeaderParams,
} from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { useWorkbenchGrid } from '../../shared/ui/workbenchGridTheme';
import type { MethodFolder, WavelengthScanMethodSummary } from './methodApi';

export type LibraryEntry =
  | { method: WavelengthScanMethodSummary; folder?: never }
  | { folder: MethodFolder; method?: never };

export const sortLabels = {
  name: '名称', type: '类型', status: '状态', version: '版本', modified: '最后修改',
} as const;
export type SortKey = keyof typeof sortLabels;
export type LibrarySort = { field: SortKey; direction: 'asc' | 'desc' };
export type MethodGridRow = LibraryEntry & {
  id: string; selected: boolean; name: ReactNode; type: string; model: string;
  status: ReactNode; version: string; modified: ReactNode; actions: ReactNode;
};

const modules = [CellStyleModule, ClientSideRowModelModule, RenderApiModule, RowApiModule, RowSelectionModule, ScrollApiModule];
const selection = { mode: 'singleRow', checkboxes: false, enableClickSelection: false } as const;

type Props = {
  rows: MethodGridRow[];
  sort: LibrarySort;
  dense: boolean;
  rowMetadata: boolean;
  onSort: (field: SortKey, keyboardHeader?: HTMLElement) => void;
  onSortHeaderReady: (field: SortKey, element: HTMLElement, revealColumn?: () => void) => void;
  select: (entry: LibraryEntry) => void;
  open: (entry: LibraryEntry) => void;
  menu: (entry: LibraryEntry, anchor: HTMLElement, position?: { top: number; left: number }) => void;
};

function MethodSortHeader({ api, column, eGridHeader, field, direction, onSort, onSortHeaderReady }: IHeaderParams<MethodGridRow> & {
  field: SortKey;
  direction?: LibrarySort['direction'];
  onSort: Props['onSort'];
  onSortHeaderReady: Props['onSortHeaderReady'];
}) {
  useLayoutEffect(() => {
    if (!direction) return;
    eGridHeader.setAttribute('aria-sort', direction === 'asc' ? 'ascending' : 'descending');
    onSortHeaderReady(field, eGridHeader, () => api.ensureColumnVisible(column));
    return () => { eGridHeader.removeAttribute('aria-sort'); };
  }, [api, column, direction, eGridHeader, field, onSortHeaderReady]);

  return <button type="button" className="wb-cell-link"
    aria-label={`按${sortLabels[field]}排序`}
    aria-pressed={Boolean(direction)} onClick={() => onSort(field)}
    style={{ color: direction ? 'var(--wb-accent)' : 'var(--wb-text)' }}>
    {sortLabels[field]}{direction === 'asc' ? ' ↑' : direction === 'desc' ? ' ↓' : ''}
  </button>;
}

export function MethodLibraryGrid({ rows, sort, dense, rowMetadata, onSort, onSortHeaderReady, select, open, menu }: Props) {
  const theme = useWorkbenchGrid(dense);
  // Keep AG Grid's 16px overlay scrollbar below the clickable headers when columns overflow.
  const headerOnlyTheme = useMemo(() => theme.withParams({ autoHeightMinBodyHeight: 16 }), [theme]);
  const [api, setApi] = useState<GridApi<MethodGridRow>>();
  const dataRendered = useRef(false);
  const pendingHeaderReady = useRef<() => void>(undefined);
  const headerOnly = rows.length === 0;
  const notifySortHeaderReady = useCallback<Props['onSortHeaderReady']>((field, element, revealColumn) => {
    if (dataRendered.current || headerOnly) onSortHeaderReady(field, element, dataRendered.current ? revealColumn : undefined);
    else pendingHeaderReady.current = () => {
      if (element.isConnected) onSortHeaderReady(field, element, revealColumn);
    };
  }, [headerOnly, onSortHeaderReady]);

  useEffect(() => {
    if (!api || api.isDestroyed()) return;
    const selected = rows.find(row => row.selected);
    const node = selected && api.getRowNode(selected.id);
    if (node && !node.isSelected()) node.setSelected(true, true);
    else if (!node && api.getSelectedRows().length) api.deselectAll();
  }, [api, rows]);

  const columns = useMemo<ColDef<MethodGridRow>[]>(() => {
    const cell = (field: 'name' | 'status' | 'modified' | 'actions') => ({ data }: ICellRendererParams<MethodGridRow>) => data?.[field];
    const header = (field: SortKey): ColDef<MethodGridRow> => ({
      headerName: sortLabels[field],
      // AG Grid puts keyboard focus on the columnheader, not on its custom sort button.
      suppressHeaderKeyboardEvent: ({ event }) => {
        if ((event.key !== 'Enter' && event.key !== ' ') || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey
          || !(event.target instanceof HTMLElement) || event.target.getAttribute('role') !== 'columnheader') return false;
        event.preventDefault();
        if (!event.repeat) onSort(field, event.target);
        return true;
      },
      headerComponent: MethodSortHeader,
      headerComponentParams: { field, direction: sort.field === field ? sort.direction : undefined, onSort, onSortHeaderReady: notifySortHeaderReady },
    });
    return [
      { colId: 'name', ...header('name'), flex: 1, minWidth: 195, cellStyle: { paddingInline: '8px' }, cellRenderer: cell('name') },
      { colId: 'type', ...header('type'), field: 'type', width: 137 },
      { colId: 'status', ...header('status'), width: 96, cellRenderer: cell('status') },
      { colId: 'modified', ...header('modified'), width: 139, cellRenderer: cell('modified') },
      { colId: 'model', headerName: '仪器', field: 'model', width: 128 },
      { colId: 'version', ...header('version'), field: 'version', width: 90 },
      { colId: 'actions', headerName: '', width: 69, pinned: 'right', cellStyle: { paddingInline: '4px' }, cellRenderer: cell('actions') },
    ];
  }, [sort, onSort, notifySortHeaderReady]);

  return <div role="region" aria-label="方法库表格区域" style={{ minWidth: 0 }}>
    <AgGridReact<MethodGridRow>
      modules={modules} theme={rows.length ? theme : headerOnlyTheme} rowHeight={rowMetadata ? (dense ? 54 : 60) : (dense ? 36 : 42)}
      domLayout="autoHeight" rowData={rows} columnDefs={columns} suppressOverlays={['noRows']}
      suppressColumnVirtualisation defaultColDef={{ sortable: false, resizable: false, suppressMovable: true }}
      rowSelection={selection} preventDefaultOnContextMenu
      getRowId={({ data }) => data.id} onGridReady={event => { event.api.setGridAriaProperty('label', '方法库列表'); setApi(event.api); }}
      onFirstDataRendered={() => {
        // The public scroll API is ready now; don't recreate the Grid's columns to signal it.
        dataRendered.current = true;
        const ready = pendingHeaderReady.current;
        pendingHeaderReady.current = undefined;
        ready?.();
      }}
      onRowClicked={({ data }) => { if (data) select(data); }}
      onRowDoubleClicked={({ data, event }) => { if (data && !(event?.target instanceof Element && event.target.closest('button'))) open(data); }}
      onCellContextMenu={({ data, event }) => {
        if (!data || !(event instanceof MouseEvent) || !(event.target instanceof HTMLElement || event.target instanceof SVGElement)) return;
        event.preventDefault();
        const anchor = event.target.closest<HTMLElement>('[role="gridcell"]');
        if (anchor) menu(data, anchor, { top: event.clientY, left: event.clientX });
      }}
      onCellFocused={event => {
        if (event.rowIndex == null || event.rowPinned) return;
        const row = event.api.getDisplayedRowAtIndex(event.rowIndex)?.data;
        if (row) select(row);
      }}
      onCellKeyDown={({ event, data }) => {
        if (!data || !(event instanceof KeyboardEvent) || !(event.target instanceof HTMLElement)) return;
        if (event.target.closest('button')) return;
        if (event.key === 'ContextMenu' || (event.shiftKey && event.key === 'F10')) {
          event.preventDefault();
          menu(data, event.target);
        } else if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          select(data);
          if (event.key === 'Enter') open(data);
        }
      }}
    />
  </div>;
}
