import { Activity, lazy, Suspense, useCallback, useEffect, useMemo, useState, type KeyboardEvent } from 'react';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import CssBaseline from '@mui/material/CssBaseline';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import { ThemeProvider } from '@mui/material/styles';
import AssessmentOutlinedIcon from '@mui/icons-material/AssessmentOutlined';
import CloseIcon from '@mui/icons-material/Close';
import DarkModeOutlinedIcon from '@mui/icons-material/DarkModeOutlined';
import DeveloperBoardOutlinedIcon from '@mui/icons-material/DeveloperBoardOutlined';
import HistoryIcon from '@mui/icons-material/History';
import LightModeOutlinedIcon from '@mui/icons-material/LightModeOutlined';
import ScienceOutlinedIcon from '@mui/icons-material/ScienceOutlined';
import SettingsInputComponentOutlinedIcon from '@mui/icons-material/SettingsInputComponentOutlined';
import ShowChartIcon from '@mui/icons-material/ShowChart';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { InstrumentsWorkspace } from '../features/instruments/InstrumentsWorkspace';
import { AcquisitionWorkspace, acquisitionTitle, MeasurementWorkspace, RecoveryWorkspace } from '../features/measurement/AcquisitionWorkspaces';
import type { AcquisitionRecord } from '../features/measurement/acquisitionTypes';
import { createMockRuntime, isMockDirty, mockTaskIds } from '../features/measurement/mockMeasurement';
import { useAcquisitionConsole, type AcquisitionClients } from '../features/measurement/useAcquisitionConsole';
import { createDocumentStore, documentKey, type ToolDocument, type WorkbenchDocument } from '../workbench/documents';
import { createWorkbenchTheme } from './theme';
import './workbench.css';

const HistoryWorkspace = lazy(async () => ({ default: (await import('../features/measurement/HistoryWorkspace')).HistoryWorkspace }));
const MeasurementMock = lazy(async () => ({ default: (await import('../features/measurement/MeasurementMock')).MeasurementMock }));

const tools = [
  { kind: 'measurement', title: '独立测量', icon: ShowChartIcon },
  { kind: 'history', title: '采集历史', icon: HistoryIcon },
  { kind: 'instruments', title: '仪器管理', icon: DeveloperBoardOutlinedIcon },
  { kind: 'recovery', title: '状态与恢复', icon: SettingsInputComponentOutlinedIcon },
] as const;

function titleOf(document: WorkbenchDocument) {
  if (document.kind === 'mock') return document.taskId;
  if (document.kind === 'acquisition') return document.title;
  return tools.find((tool) => tool.kind === document.kind)?.title ?? document.kind;
}

function preference(key: string) {
  try { return localStorage.getItem(`flow-pilot-${key}-v1`); } catch { return null; }
}

function writePreference(key: string, value: string) {
  try { localStorage.setItem(`flow-pilot-${key}-v1`, value); } catch { /* The active session still uses this preference. */ }
}

const signalLabels = { connecting: '连接中', connected: '已连接', reconnecting: '正在重连', disconnected: '已断开' };

export function Workbench({ simulationOnly = false, ...clients }: AcquisitionClients & { simulationOnly?: boolean }) {
  const [query] = useState(() => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 15_000 } } }));
  const [runtime] = useState(() => createMockRuntime(query));
  const [documentsStore] = useState(() => {
    if (!simulationOnly) return createDocumentStore();
    runtime.session(mockTaskIds[0]);
    return createDocumentStore({ kind: 'mock', taskId: mockTaskIds[0] });
  });
  const [dark, setDark] = useState(() => preference('theme') === 'dark');
  const [dense, setDense] = useState(() => preference('density') === 'compact');
  const [closeTask, setCloseTask] = useState<string | null>(null);
  const [closing, setClosing] = useState(false);
  const theme = useMemo(() => createWorkbenchTheme(dark), [dark]);
  const documents = useStore(documentsStore, (state) => state.documents);
  const active = useStore(documentsStore, (state) => state.active);
  const open = useStore(documentsStore, (state) => state.open);
  const close = useStore(documentsStore, (state) => state.close);
  const consoleState = useAcquisitionConsole(clients, { enabled: !simulationOnly });
  const { api, setRegisteredInstruments, systemStatus, serverReachable, statusError, realtimeState } = consoleState;
  const status = systemStatus?.deviceHostReadiness;
  const current = systemStatus?.currentInstrument;

  const activate = useCallback((document: WorkbenchDocument) => {
    const currentDocument = documentsStore.getState().active;
    if (currentDocument.kind === 'mock' && documentKey(document) !== documentKey(currentDocument)) {
      const pending = runtime.commitEditor(currentDocument.taskId);
      if (pending) {
        void pending.then(() => open(document));
        return;
      }
    }
    open(document);
  }, [documentsStore, open, runtime]);

  useEffect(() => {
    if (simulationOnly || !api.instruments) return;
    let disposed = false;
    void api.instruments.list().then((items) => { if (!disposed) setRegisteredInstruments(items); }).catch(() => {
      // The instrument workspace reports the GET error when the user opens it.
    });
    return () => { disposed = true; };
  }, [api, setRegisteredInstruments, simulationOnly]);

  const openAcquisition = useCallback((row: AcquisitionRecord) => {
    activate({ kind: 'acquisition', acquisitionId: row.acquisitionId, title: acquisitionTitle(row) });
  }, [activate]);

  function openTool(kind: ToolDocument) {
    activate({ kind });
  }

  function openDemo(taskId: string) {
    runtime.session(taskId);
    activate({ kind: 'mock', taskId });
  }

  async function closeDocument(document: WorkbenchDocument) {
    if (document.kind === 'mock') {
      await runtime.commitEditor(document.taskId);
      const session = runtime.session(document.taskId).getState();
      if (session.saving) return;
      if (isMockDirty(session)) {
        setCloseTask(document.taskId);
        return;
      }
      runtime.release(document.taskId);
    }
    close(documentKey(document));
  }

  async function finishClose(taskId: string, save: boolean) {
    setClosing(true);
    try {
      if (save && !await runtime.save(taskId)) {
        // Reopen the captured document so the operator sees its validation error.
        openDemo(taskId);
        return;
      }
      runtime.release(taskId);
      close(documentKey({ kind: 'mock', taskId }));
    } finally {
      setCloseTask(null);
      setClosing(false);
    }
  }

  function handleTabKeys(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    const nextIndex = {
      ArrowLeft: (index + documents.length - 1) % documents.length,
      ArrowRight: (index + 1) % documents.length,
      Home: 0,
      End: documents.length - 1,
    }[event.key];
    if (nextIndex === undefined) return;
    event.preventDefault();
    const next = documents[nextIndex];
    activate(next);
    event.currentTarget.ownerDocument.getElementById(`tab-${documentKey(next)}`)?.focus();
  }

  function renderDocument(document: WorkbenchDocument, visible: boolean) {
    switch (document.kind) {
      case 'measurement': return <MeasurementWorkspace runtime={consoleState} />;
      case 'history': return <HistoryWorkspace runtime={consoleState} open={openAcquisition} dense={dense} visible={visible} />;
      case 'acquisition': return <AcquisitionWorkspace runtime={consoleState} acquisitionId={document.acquisitionId} />;
      case 'instruments': return <InstrumentsWorkspace api={api.instruments} selection={systemStatus?.instrumentSelection}
        instruments={consoleState.registeredInstruments} onInstrumentsChanged={setRegisteredInstruments}
        onSelectionChanged={consoleState.resync} />;
      case 'recovery': return <RecoveryWorkspace runtime={consoleState} />;
      case 'mock': return <MeasurementMock runtime={runtime} taskId={document.taskId} dense={dense} visible={visible} />;
    }
  }

  return <ThemeProvider theme={theme}><QueryClientProvider client={query}>
    <CssBaseline enableColorScheme />
    <Box className="wb-shell" data-density={dense ? 'compact' : 'standard'} lang="zh-CN" sx={{
      '--wb-bg': theme.palette.background.default, '--wb-surface': theme.palette.background.paper,
      '--wb-rule': theme.palette.divider, '--wb-text': theme.palette.text.primary,
      '--wb-muted': theme.palette.text.secondary, '--wb-accent': theme.palette.primary.main,
      '--wb-hover': theme.palette.action.hover, colorScheme: dark ? 'dark' : 'light',
    }} onKeyDown={(event) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's' && active.kind === 'mock') {
        event.preventDefault();
        void runtime.save(active.taskId);
      }
    }}>
      <header className="wb-top">
        <div className="wb-brand"><span className="wb-mark"><ShowChartIcon fontSize="small" /></span><strong>Flow Pilot</strong><span className="wb-separator" /><span>光谱工作站</span></div>
        <div className="wb-top-actions">
          {simulationOnly && <span className="wb-pill">模拟环境</span>}
          <Button color="inherit" onClick={() => { setDense(!dense); writePreference('density', dense ? 'standard' : 'compact'); }}
            aria-pressed={dense}>{dense ? '紧凑密度' : '标准密度'}</Button>
          <IconButton color="inherit" onClick={() => { setDark(!dark); writePreference('theme', dark ? 'light' : 'dark'); }}
            aria-label={dark ? '切换浅色主题' : '切换深色主题'}>{dark ? <LightModeOutlinedIcon /> : <DarkModeOutlinedIcon />}</IconButton>
        </div>
      </header>
      <aside className="wb-side">
        {!simulationOnly && <nav aria-label="采集工作区">
          <p className="wb-nav-label">采集工作区</p>
          {tools.map(({ kind, title, icon: Icon }) => <button key={kind} type="button" className="wb-nav-item"
            aria-current={active.kind === kind || (kind === 'history' && active.kind === 'acquisition') ? 'page' : undefined}
            onClick={() => openTool(kind)}><Icon fontSize="small" /><span>{title}</span></button>)}
        </nav>}
        <nav aria-label="测量演示">
          <p className="wb-nav-label">测量演示</p>
          {mockTaskIds.map((id) => <button key={id} type="button" className="wb-nav-item"
            aria-current={active.kind === 'mock' && active.taskId === id ? 'page' : undefined} onClick={() => openDemo(id)}>
            <ScienceOutlinedIcon fontSize="small" /><span>{id}</span>
          </button>)}
        </nav>
      </aside>
      <main className="wb-sheet">
        <div className="wb-tabs" role="tablist" aria-label="工作台文档">
          {documents.map((document, index) => {
            const key = documentKey(document);
            const selected = key === documentKey(active);
            const title = titleOf(document);
            return <div className="wb-tab" data-selected={selected} key={key}>
              <button type="button" id={`tab-${key}`} role="tab" aria-selected={selected} aria-controls={`panel-${key}`}
                tabIndex={selected ? 0 : -1} onClick={() => activate(document)} onKeyDown={(event) => handleTabKeys(event, index)}>
                <AssessmentOutlinedIcon fontSize="inherit" />{title}
              </button>
              <IconButton aria-label={`关闭 ${title}`} onClick={() => void closeDocument(document)}><CloseIcon fontSize="inherit" /></IconButton>
            </div>;
          })}
        </div>
        {documents.map((document) => {
          const key = documentKey(document);
          const visible = key === documentKey(active);
          return <Activity key={key} mode={visible ? 'visible' : 'hidden'}>
            <div id={`panel-${key}`} role="tabpanel" aria-labelledby={`tab-${key}`} className="wb-document">
              <Suspense fallback={<div className="wb-workspace" aria-busy="true">正在打开文档…</div>}>
                {renderDocument(document, visible)}
              </Suspense>
            </div>
          </Activity>;
        })}
      </main>
      <footer className="wb-footer" aria-label="工作台状态">
        {simulationOnly ? <span><i className="wb-dot warning" /> 模拟数据 · 无仪器连接</span> : <>
          <button type="button" onClick={() => openTool('instruments')}><i className={`wb-dot ${status?.instrumentLinkState === 'CONNECTED' ? 'good' : 'warning'}`} />
            {current ? `${current.displayName ?? current.serialNumber} · ${current.serialNumber}` : '未选择仪器'}</button>
          <button type="button" onClick={() => openTool('recovery')}><i className={`wb-dot ${serverReachable && !statusError && systemStatus ? 'good' : 'warning'}`} />
            Server {serverReachable && !statusError && systemStatus ? '可用' : '状态待核对'}</button>
          <button type="button" onClick={() => openTool('recovery')}><i className={`wb-dot ${realtimeState === 'connected' ? 'good' : 'warning'}`} />
            SignalR {signalLabels[realtimeState]}</button>
          <button type="button" className="wb-footer-gate" onClick={() => openTool('recovery')}>
            <i className={`wb-dot ${systemStatus?.canAcceptNewWork && serverReachable ? 'good' : 'warning'}`} />
            {systemStatus?.canAcceptNewWork && serverReachable ? '允许新采集' : '新采集受限'}</button>
        </>}
      </footer>
      <Dialog open={closeTask !== null} onClose={() => { if (!closing) setCloseTask(null); }}>
        <DialogTitle>保存 {closeTask} 的草稿？</DialogTitle>
        <DialogContent>此测量文档有未保存的更改。</DialogContent>
        <DialogActions>
          <Button disabled={closing} onClick={() => setCloseTask(null)}>取消关闭</Button>
          <Button disabled={closing} onClick={() => { if (closeTask) void finishClose(closeTask, false); }}>放弃更改</Button>
          <Button disabled={closing} variant="contained" onClick={() => { if (closeTask) void finishClose(closeTask, true); }}>保存并关闭</Button>
        </DialogActions>
      </Dialog>
    </Box>
  </QueryClientProvider></ThemeProvider>;
}
