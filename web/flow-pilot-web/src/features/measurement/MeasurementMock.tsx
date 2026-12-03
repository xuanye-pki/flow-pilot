import { useEffect, useMemo, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import TextField from '@mui/material/TextField';
import SaveOutlinedIcon from '@mui/icons-material/SaveOutlined';
import { CellStyleModule, ClientSideRowModelModule, NumberEditorModule, TextEditorModule, type ColDef } from 'ag-grid-community';
import { AgGridReact } from 'ag-grid-react';
import { useStore } from 'zustand';
import { SpectrumWorkspace } from './AcquisitionWorkspaces';
import { useWorkbenchGrid } from './gridTheme';
import { isMockDirty, mockSpectrum, type MockRuntime, type MockSample } from './mockMeasurement';

const modules = [CellStyleModule, ClientSideRowModelModule, NumberEditorModule, TextEditorModule];
const columns: ColDef<MockSample>[] = [
  { field: 'name', headerName: '样品名称 · 输入', editable: true, flex: 1, minWidth: 150 },
  { field: 'dilution', headerName: '稀释倍数 · 输入', editable: true, flex: 1, type: 'numericColumn',
    valueFormatter: ({ value }) => value ?? '—' },
  { field: 'signal', headerName: '吸光度 · 只读', flex: 1, type: 'numericColumn', valueFormatter: ({ value }) => value ?? '—' },
];

export function MeasurementMock({ taskId, runtime, dense, visible }: {
  taskId: string; runtime: MockRuntime; dense: boolean; visible: boolean;
}) {
  const store = runtime.session(taskId);
  const draft = useStore(store, (state) => state.draft);
  const revision = useStore(store, (state) => state.base.revision);
  const dirty = useStore(store, isMockDirty);
  const error = useStore(store, (state) => state.error);
  const saving = useStore(store, (state) => state.saving);
  const change = useStore(store, (state) => state.update);
  const grid = useRef<AgGridReact<MockSample>>(null);
  const editCompletion = useRef<{ done: Promise<void>; finish(): void } | null>(null);
  const [editing, setEditing] = useState(false);
  const { acquisition, spectrum } = useMemo(() => mockSpectrum(taskId), [taskId]);
  const gridTheme = useWorkbenchGrid(dense);
  useEffect(() => runtime.registerEditor(taskId, () => {
    const pending = editCompletion.current?.done;
    if (pending) grid.current?.api?.stopEditing();
    return pending;
  }), [runtime, taskId]);

  return <div className="wb-workspace wb-mock">
    <header className="wb-workspace-heading">
      <div><h1>测量演示 <span className="wb-pill">模拟</span></h1><p>{taskId} · 草稿版本 {revision}{dirty ? ' · 未保存' : ''}</p></div>
      <div className="wb-command-bar">
        <Button variant="contained" startIcon={<SaveOutlinedIcon />} disabled={(!dirty && !editing) || saving}
          onClick={() => void runtime.save(taskId)}>保存草稿</Button>
        <Button variant="outlined" disabled>执行测量</Button>
      </div>
    </header>
    {error && <Alert severity="error">{error}</Alert>}
    <SpectrumWorkspace layoutId={taskId} acquisition={acquisition} spectrum={spectrum} inspector={<section className="wb-mock-fields">
      <div className="wb-section-head"><div><h2>方法参数</h2><p>编辑独立草稿。图中为模拟原谱。</p></div></div>
      <TextField label="起始波长 (nm)" type="number" value={draft.from} disabled={saving}
        onChange={(event) => change((copy) => ({ ...copy, from: event.target.value }))} />
      <TextField label="结束波长 (nm)" type="number" value={draft.to} disabled={saving}
        onChange={(event) => change((copy) => ({ ...copy, to: event.target.value }))} />
    </section>} samples={<section className="wb-mock-samples" aria-label="样品表">
      <div className="wb-section-head"><h2>样品表</h2><p>双击输入列以编辑</p></div>
      <div className="wb-grid wb-sample-grid">
        {visible && <AgGridReact ref={grid} modules={modules} theme={gridTheme} rowData={draft.rows} columnDefs={columns}
          onCellEditingStarted={() => {
            let finish = () => {};
            const done = new Promise<void>((resolve) => { finish = resolve; });
            editCompletion.current = { done, finish };
            setEditing(true);
          }} onCellEditingStopped={() => {
            editCompletion.current?.finish();
            editCompletion.current = null;
            setEditing(false);
          }}
          readOnlyEdit getRowId={({ data }) => data.rowId}
          onCellEditRequest={({ colDef, data, newValue }) => change((copy) => ({ ...copy, rows: copy.rows.map((row) => {
            if (row.rowId !== data.rowId) return row;
            if (colDef.field === 'name') return { ...row, name: String(newValue ?? '') };
            if (colDef.field === 'dilution') return { ...row, dilution: newValue === null || newValue === '' ? null : Number(newValue) };
            return row;
          }) }))} />}
      </div>
    </section>} />
  </div>;
}
