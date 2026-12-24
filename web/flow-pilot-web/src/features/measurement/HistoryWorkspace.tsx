import { FormTextField } from '../../shared/ui/form';
import { useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { ClientSideRowModelModule, type ColDef, type ICellRendererParams } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import type { AcquisitionRecord } from './acquisitionTypes';
import { acquisitionTitle, coverageLabels, stateLabels, type AcquisitionConsole } from './AcquisitionWorkspaces';
import { useWorkbenchGrid } from '../../shared/ui/workbenchGridTheme';

const modules = [ClientSideRowModelModule];

function resolveHistoryResultUnit(row?: AcquisitionRecord | null): string {
  if (!row) return '—';
  const explicitUnit = row.resultUnit || row.methodSnapshot.resultUnit;
  if (explicitUnit) return explicitUnit;
  const mode = row.measurementMode || row.methodSnapshot.measurementMode;
  if (!mode) return '—';
  if (mode === 'Absorbance') return 'A';
  if (mode === 'PercentTransmittance') return '%T';
  return mode;
}

export function HistoryWorkspace({ runtime, open, dense, visible }: {
  runtime: AcquisitionConsole; open: (row: AcquisitionRecord) => void; dense: boolean; visible: boolean;
}) {
  const { t, i18n: activeI18n } = useTranslation('measurement');
  const [search, setSearch] = useState('');
  const gridTheme = useWorkbenchGrid(dense);
  const dateFormat = useMemo(
    () => new Intl.DateTimeFormat(activeI18n.resolvedLanguage ?? getActiveLocale(), { dateStyle: 'short', timeStyle: 'medium' }),
    [activeI18n.resolvedLanguage],
  );
  const needle = search.trim().toLowerCase();
  const rows = useMemo(() => runtime.acquisitions.filter((row) =>
    `${row.sampleLabel ?? ''} ${row.acquisitionId} ${row.instrumentId} ${row.methodCode ?? ''} ${row.methodName ?? ''} ${row.methodRevisionId ?? ''} ${row.measurementMode ?? ''} ${row.resultUnit ?? ''}`
      .toLowerCase()
      .includes(needle),
  ), [runtime.acquisitions, needle]);
  const columns = useMemo<ColDef<AcquisitionRecord>[]>(() => [
    { headerName: t('history.columns.sample'), flex: 1.2, minWidth: 140, valueGetter: ({ data }) => data ? acquisitionTitle(data) : '',
      cellRenderer: ({ data }: ICellRendererParams<AcquisitionRecord>) => data &&
        <button type="button" className="wb-cell-link" onClick={() => open(data)}>{acquisitionTitle(data)}</button> },
    { headerName: t('history.columns.sourceMethod'), flex: 1.2, minWidth: 140,
      valueGetter: ({ data }) => {
        if (!data) return '—';
        const revId = data.methodRevisionId ?? data.methodSnapshot.methodRevisionId;
        if (!revId) return t('history.manualSource');
        const name = data.methodName ?? data.methodSnapshot.methodName ?? t('history.publishedMethod');
        const revNum = data.methodRevisionNumber ?? data.methodSnapshot.methodRevisionNumber;
        return revNum ? `${name} · V${revNum}` : name;
      } },
    { headerName: t('history.columns.state'), flex: 0.7, minWidth: 96, valueGetter: ({ data }) => data ? stateLabels[data.state] : '—' },
    { headerName: t('history.columns.coverage'), flex: 0.75, minWidth: 100, valueGetter: ({ data }) => data ? coverageLabels[data.coverageState] : '—' },
    { headerName: t('history.columns.resultUnit'), flex: 0.6, minWidth: 84, valueGetter: ({ data }) => resolveHistoryResultUnit(data) },
    { headerName: t('history.columns.instrumentId'), field: 'instrumentId', flex: 0.95, minWidth: 130 },
    { headerName: t('history.columns.createdAt'), field: 'createdAtUtc', flex: 1, minWidth: 155,
      valueFormatter: ({ value }) => value ? dateFormat.format(new Date(value)) : '—' },
    { headerName: t('history.columns.open'), width: 78, sortable: false,
      cellRenderer: ({ data }: ICellRendererParams<AcquisitionRecord>) => data &&
        <button type="button" className="wb-grid-icon" aria-label={t('history.openAcquisition', { title: acquisitionTitle(data) })} onClick={() => open(data)}>
          <OpenInNewIcon fontSize="inherit" />
        </button> },
  ], [dateFormat, open, t]);

  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>{t('history.title')}</h1><p>{t('history.subtitle')}</p></div>
      <Button variant="outlined" onClick={() => void runtime.resync()}>{t('history.refresh')}</Button>
    </header>
    {runtime.historyError && <Alert severity="warning">{t('history.unavailable', { error: runtime.historyError })}</Alert>}
    <section className="wb-history">
      <div className="wb-section-head"><p>{t('history.loadedCount', { loaded: runtime.acquisitions.length, total: runtime.totalCount })}</p>
        <FormTextField label={t('history.searchLabel')} value={search} onChange={(event) => setSearch(event.target.value)} />
      </div>
      {rows.length ? <div className="wb-grid" aria-label={t('history.gridAriaLabel')}>
        {visible && <AgGridReact modules={modules} theme={gridTheme} rowData={rows} columnDefs={columns}
          getRowId={({ data }) => data.acquisitionId} onRowDoubleClicked={({ data }) => { if (data) open(data); }} />}
      </div> : !runtime.historyError && <p className="wb-empty">{needle ? t('history.emptyFiltered') : t('history.empty')}</p>}
    </section>
  </div>;
}
