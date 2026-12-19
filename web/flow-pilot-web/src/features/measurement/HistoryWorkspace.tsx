import { useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import TextField from '@mui/material/TextField';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { ClientSideRowModelModule, type ColDef, type ICellRendererParams } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import type { AcquisitionRecord } from './acquisitionTypes';
import { acquisitionTitle, coverageLabels, stateLabels, type AcquisitionConsole } from './AcquisitionWorkspaces';
import { useWorkbenchGrid } from '../../shared/ui/workbenchGridTheme';

const modules = [ClientSideRowModelModule];
const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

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
  const [search, setSearch] = useState('');
  const gridTheme = useWorkbenchGrid(dense);
  const needle = search.trim().toLowerCase();
  const rows = useMemo(() => runtime.acquisitions.filter((row) =>
    `${row.sampleLabel ?? ''} ${row.acquisitionId} ${row.instrumentId} ${row.methodCode ?? ''} ${row.methodName ?? ''} ${row.methodRevisionId ?? ''} ${row.measurementMode ?? ''} ${row.resultUnit ?? ''}`
      .toLowerCase()
      .includes(needle),
  ), [runtime.acquisitions, needle]);
  const columns = useMemo<ColDef<AcquisitionRecord>[]>(() => [
    { headerName: '样品', flex: 1.2, minWidth: 140, valueGetter: ({ data }) => data ? acquisitionTitle(data) : '',
      cellRenderer: ({ data }: ICellRendererParams<AcquisitionRecord>) => data &&
        <button type="button" className="wb-cell-link" onClick={() => open(data)}>{acquisitionTitle(data)}</button> },
    { headerName: '来源 / 方法', flex: 1.2, minWidth: 140,
      valueGetter: ({ data }) => {
        if (!data) return '—';
        const revId = data.methodRevisionId ?? data.methodSnapshot.methodRevisionId;
        if (!revId) return '手动输入';
        const name = data.methodName ?? data.methodSnapshot.methodName ?? '已发布方法';
        const revNum = data.methodRevisionNumber ?? data.methodSnapshot.methodRevisionNumber;
        return revNum ? `${name} · V${revNum}` : name;
      } },
    { headerName: '状态', flex: 0.7, minWidth: 96, valueGetter: ({ data }) => data ? stateLabels[data.state] : '—' },
    { headerName: '数据覆盖', flex: 0.75, minWidth: 100, valueGetter: ({ data }) => data ? coverageLabels[data.coverageState] : '—' },
    { headerName: '结果单位', flex: 0.6, minWidth: 84, valueGetter: ({ data }) => resolveHistoryResultUnit(data) },
    { headerName: '仪器 ID', field: 'instrumentId', flex: 0.95, minWidth: 130 },
    { headerName: '创建时间', field: 'createdAtUtc', flex: 1, minWidth: 155,
      valueFormatter: ({ value }) => value ? dateFormat.format(new Date(value)) : '—' },
    { headerName: '打开', width: 78, sortable: false,
      cellRenderer: ({ data }: ICellRendererParams<AcquisitionRecord>) => data &&
        <button type="button" className="wb-grid-icon" aria-label={`打开采集 ${acquisitionTitle(data)}`} onClick={() => open(data)}>
          <OpenInNewIcon fontSize="inherit" />
        </button> },
  ], [open]);

  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>采集历史</h1><p>打开记录以查看原谱及采集证据</p></div>
      <Button variant="outlined" onClick={() => void runtime.resync()}>刷新记录</Button>
    </header>
    {runtime.historyError && <Alert severity="warning">采集历史不可用：{runtime.historyError}</Alert>}
    <section className="wb-history">
      <div className="wb-section-head"><p>已加载 {runtime.acquisitions.length} / {runtime.totalCount} 条</p>
        <TextField label="搜索采集记录" value={search} onChange={(event) => setSearch(event.target.value)} />
      </div>
      {rows.length ? <div className="wb-grid" aria-label="采集历史表格">
        {visible && <AgGridReact modules={modules} theme={gridTheme} rowData={rows} columnDefs={columns}
          getRowId={({ data }) => data.acquisitionId} onRowDoubleClicked={({ data }) => { if (data) open(data); }} />}
      </div> : !runtime.historyError && <p className="wb-empty">{needle ? '没有匹配的采集记录' : '暂无采集记录'}</p>}
    </section>
  </div>;
}
