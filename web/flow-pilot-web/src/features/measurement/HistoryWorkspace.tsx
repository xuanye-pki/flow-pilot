import { useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import TextField from '@mui/material/TextField';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { ClientSideRowModelModule, type ColDef, type ICellRendererParams } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import type { AcquisitionRecord } from './acquisitionTypes';
import { acquisitionTitle, coverageLabels, stateLabels, type AcquisitionConsole } from './AcquisitionWorkspaces';
import { useWorkbenchGrid } from './gridTheme';

const modules = [ClientSideRowModelModule];
const dateFormat = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

export function HistoryWorkspace({ runtime, open, dense, visible }: {
  runtime: AcquisitionConsole; open: (row: AcquisitionRecord) => void; dense: boolean; visible: boolean;
}) {
  const [search, setSearch] = useState('');
  const gridTheme = useWorkbenchGrid(dense);
  const needle = search.trim().toLowerCase();
  const rows = useMemo(() => runtime.acquisitions.filter((row) =>
    `${row.sampleLabel ?? ''} ${row.acquisitionId} ${row.instrumentId}`.toLowerCase().includes(needle),
  ), [runtime.acquisitions, needle]);
  const columns = useMemo<ColDef<AcquisitionRecord>[]>(() => [
    { headerName: '样品', flex: 1.3, minWidth: 150, valueGetter: ({ data }) => data ? acquisitionTitle(data) : '',
      cellRenderer: ({ data }: ICellRendererParams<AcquisitionRecord>) => data &&
        <button type="button" className="wb-cell-link" onClick={() => open(data)}>{acquisitionTitle(data)}</button> },
    { headerName: '状态', flex: 0.7, minWidth: 100, valueGetter: ({ data }) => data ? stateLabels[data.state] : '—' },
    { headerName: '数据覆盖', flex: 0.8, minWidth: 110, valueGetter: ({ data }) => data ? coverageLabels[data.coverageState] : '—' },
    { headerName: '仪器 ID', field: 'instrumentId', flex: 1, minWidth: 140 },
    { headerName: '创建时间', field: 'createdAtUtc', flex: 1, minWidth: 160,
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
