import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { i18n } from '../../../shared/i18n';
import {
  CellStyleModule, ClientSideRowModelModule, RenderApiModule, RowApiModule, RowSelectionModule, ScrollApiModule, type ColDef, type GridApi, type ICellRendererParams, type IHeaderParams,
} from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { useWorkbenchGrid } from '../../../shared/ui/workbenchGridTheme';
import type { MethodFolder, WavelengthScanMethodSummary } from '../api/methodApi';

export type LibraryEntry =
  | { method: WavelengthScanMethodSummary; folder?: never }
  | { folder: MethodFolder; method?: never };

export const sortLabels = {
  get name() { return i18n.t('methods:library.sortLabels.name'); },
  get type() { return i18n.t('methods:library.sortLabels.type'); },
  get status() { return i18n.t('methods:library.sortLabels.status'); },
  get version() { return i18n.t('methods:library.sortLabels.version'); },
  get modified() { return i18n.t('methods:library.sortLabels.modified'); },
} as const;
export type SortKey = keyof typeof sortLabels;
export type LibrarySort = { field: SortKey; direction: 'asc' | 'desc' };
export type MethodGridRow = LibraryEntry & {
  id: string; selected: boolean; favorite: ReactNode; name: ReactNode; type: ReactNode; model: string;
  status: ReactNode; version: string; modified: ReactNode; actions: ReactNode;
};

const modules = [CellStyleModule, ClientSideRowModelModule, RenderApiModule, RowApiModule, RowSelectionModule, ScrollApiModule];
const selection = { mode: 'singleRow', checkboxes: false, enableClickSelection: false } as const;

type Props = {
  rows: MethodGridRow[];
  sort: LibrarySort;
  dense: boolean;
  favoriteHeader: ReactNode;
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
  const { t } = useTranslation('methods');
  useLayoutEffect(() => {
    if (!direction) return;
    eGridHeader.setAttribute('aria-sort', direction === 'asc' ? 'ascending' : 'descending');
    onSortHeaderReady(field, eGridHeader, () => api.ensureColumnVisible(column));
    return () => { eGridHeader.removeAttribute('aria-sort'); };
  }, [api, column, direction, eGridHeader, field, onSortHeaderReady]);

  return <button type="button" className="wb-cell-link"
    aria-label={t('library.sortByAria', { label: sortLabels[field] })}
    aria-pressed={Boolean(direction)} onClick={() => onSort(field)}
    style={{ color: direction ? 'var(--wb-accent)' : 'var(--wb-text)' }}>
    {t(`library.columns.${field}`)}{direction === 'asc' ? ' ↑' : direction === 'desc' ? ' ↓' : ''}
  </button>;
}

export function MethodLibraryGrid({ rows, sort, dense, favoriteHeader, onSort, onSortHeaderReady, select, open, menu }: Props) {
  const { t } = useTranslation('methods');
  const baseTheme = useWorkbenchGrid(dense);
  const theme = useMemo(() => baseTheme.withParams({ wrapperBorder: false }), [baseTheme]);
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

  const columns = useMemo((): ColDef<MethodGridRow>[] => {
    const cell = (field: 'favorite' | 'name' | 'type' | 'status' | 'modified' | 'actions') => ({ data }: ICellRendererParams<MethodGridRow>) => data?.[field];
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
      { colId: 'favorite', headerName: t('library.favorites'), headerComponent: () => favoriteHeader,
        width: 38, resizable: false, cellStyle: { paddingInline: 0 }, cellRenderer: cell('favorite') },
      { colId: 'name', ...header('name'), flex: 2.2, minWidth: 210, cellRenderer: cell('name') },
      { colId: 'type', ...header('type'), width: 158, minWidth: 152, cellRenderer: cell('type') },
      { colId: 'status', ...header('status'), width: 108, minWidth: 104, cellRenderer: cell('status') },
      { colId: 'version', ...header('version'), field: 'version', width: 80, minWidth: 68, cellStyle: { textAlign: 'right' } },
      { colId: 'model', headerName: t('library.modelHeader'), field: 'model', width: 106, minWidth: 96 },
      { colId: 'modified', ...header('modified'), width: 196, minWidth: 180, cellRenderer: cell('modified') },
      { colId: 'actions', headerName: t('common.actions'), headerComponent: () => null, width: 40, resizable: false,
        pinned: 'right', cellStyle: { paddingInline: 0, borderLeft: '1px solid var(--wb-rule)' }, cellRenderer: cell('actions') },
    ];
  }, [sort, onSort, notifySortHeaderReady, t, favoriteHeader]);

  return <div role="region" aria-label={t('library.gridRegionAria')} style={{ minWidth: 0, height: headerOnly ? undefined : '100%' }}>
    <AgGridReact<MethodGridRow>
      modules={modules} theme={rows.length ? theme : headerOnlyTheme} rowHeight={dense ? 42 : 48}
      domLayout={headerOnly ? 'autoHeight' : 'normal'} rowData={rows} columnDefs={columns} suppressOverlays={['noRows']}
      suppressColumnVirtualisation defaultColDef={{ sortable: false, resizable: true, suppressMovable: true,
        cellClass: 'method-library-cell' }}
      rowSelection={selection} preventDefaultOnContextMenu
      getRowId={({ data }) => data.id} onGridReady={event => { event.api.setGridAriaProperty('label', t('library.gridLabel')); setApi(event.api); }}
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
