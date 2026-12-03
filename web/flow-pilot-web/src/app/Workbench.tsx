import { Activity, Suspense, useMemo, useState, type KeyboardEvent } from 'react';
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
import LightModeOutlinedIcon from '@mui/icons-material/LightModeOutlined';
import ScienceOutlinedIcon from '@mui/icons-material/ScienceOutlined';
import ShowChartIcon from '@mui/icons-material/ShowChart';
import { QueryClientProvider } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { useDocumentSessions } from '../workbench/sessions/useDocumentSessions';
import { createWorkbenchTheme } from './theme';
import { liveDocuments, useWorkbenchComposition, type WorkbenchProps } from './workbenchComposition';
import './workbench.css';

function preference(key: string) {
  try { return localStorage.getItem(`flow-pilot-${key}-v1`); } catch { return null; }
}

function writePreference(key: string, value: string) {
  try { localStorage.setItem(`flow-pilot-${key}-v1`, value); } catch { /* The active session still uses this preference. */ }
}

const signalLabels = { connecting: '连接中', connected: '已连接', reconnecting: '正在重连', disconnected: '已断开' };

export function Workbench({ simulationOnly = false, ...clients }: WorkbenchProps) {
  const { query, documents: documentsStore, liveNavigation, demoNavigation, runtime } = useWorkbenchComposition(simulationOnly, clients);
  const [dark, setDark] = useState(() => preference('theme') === 'dark');
  const [dense, setDense] = useState(() => preference('density') === 'compact');
  const theme = useMemo(() => createWorkbenchTheme(dark), [dark]);
  const documents = useStore(documentsStore, (state) => state.documents);
  const active = useStore(documentsStore, (state) => state.active);
  const { activate, requestClose, closeTarget, savingOnClose, finishClose, cancelClose } = useDocumentSessions(documentsStore);
  const { systemStatus, serverReachable, statusError, realtimeState } = runtime;
  const status = systemStatus?.deviceHostReadiness;
  const current = systemStatus?.currentInstrument;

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
    event.currentTarget.ownerDocument.getElementById(`tab-${next.key}`)?.focus();
  }

  return <ThemeProvider theme={theme}><QueryClientProvider client={query}>
    <CssBaseline enableColorScheme />
    <Box className="wb-shell" data-density={dense ? 'compact' : 'standard'} lang="zh-CN" sx={{
      '--wb-bg': theme.palette.background.default, '--wb-surface': theme.palette.background.paper,
      '--wb-rule': theme.palette.divider, '--wb-text': theme.palette.text.primary,
      '--wb-muted': theme.palette.text.secondary, '--wb-accent': theme.palette.primary.main,
      '--wb-hover': theme.palette.action.hover, colorScheme: dark ? 'dark' : 'light',
    }} onKeyDown={(event) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's' && active.session) {
        event.preventDefault();
        void active.session.save();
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
          {liveNavigation.map(({ document, icon: Icon }) => <button key={document.key} type="button" className="wb-nav-item"
            aria-current={active.navigationKey === document.key ? 'page' : undefined}
            onClick={() => activate(document)}><Icon fontSize="small" /><span>{document.title}</span></button>)}
        </nav>}
        <nav aria-label="测量演示">
          <p className="wb-nav-label">测量演示</p>
          {demoNavigation.map(({ key, title, open }) => <button key={key} type="button" className="wb-nav-item"
            aria-current={active.navigationKey === key ? 'page' : undefined} onClick={() => activate(open())}>
            <ScienceOutlinedIcon fontSize="small" /><span>{title}</span>
          </button>)}
        </nav>
      </aside>
      <main className="wb-sheet">
        <div className="wb-tabs" role="tablist" aria-label="工作台文档">
          {documents.map((document, index) => {
            const { key, title } = document;
            const selected = key === active.key;
            return <div className="wb-tab" data-selected={selected} key={key}>
              <button type="button" id={`tab-${key}`} role="tab" aria-selected={selected} aria-controls={`panel-${key}`}
                tabIndex={selected ? 0 : -1} onClick={() => activate(document)} onKeyDown={(event) => handleTabKeys(event, index)}>
                <AssessmentOutlinedIcon fontSize="inherit" />{title}
              </button>
              <IconButton aria-label={`关闭 ${title}`} onClick={() => void requestClose(document)}><CloseIcon fontSize="inherit" /></IconButton>
            </div>;
          })}
        </div>
        {documents.map((document) => {
          const { key } = document;
          const visible = key === active.key;
          return <Activity key={key} mode={visible ? 'visible' : 'hidden'}>
            <div id={`panel-${key}`} role="tabpanel" aria-labelledby={`tab-${key}`} className="wb-document">
              <Suspense fallback={<div className="wb-workspace" aria-busy="true">正在打开文档…</div>}>
                {document.render({ runtime, dense, visible, openDocument: activate })}
              </Suspense>
            </div>
          </Activity>;
        })}
      </main>
      <footer className="wb-footer" aria-label="工作台状态">
        {simulationOnly ? <span><i className="wb-dot warning" /> 模拟数据 · 无仪器连接</span> : <>
          <button type="button" onClick={() => activate(liveDocuments.instruments)}><i className={`wb-dot ${status?.instrumentLinkState === 'CONNECTED' ? 'good' : 'warning'}`} />
            {current ? `${current.displayName ?? current.serialNumber} · ${current.serialNumber}` : '未选择仪器'}</button>
          <button type="button" onClick={() => activate(liveDocuments.recovery)}><i className={`wb-dot ${serverReachable && !statusError && systemStatus ? 'good' : 'warning'}`} />
            Server {serverReachable && !statusError && systemStatus ? '可用' : '状态待核对'}</button>
          <button type="button" onClick={() => activate(liveDocuments.recovery)}><i className={`wb-dot ${realtimeState === 'connected' ? 'good' : 'warning'}`} />
            SignalR {signalLabels[realtimeState]}</button>
          <button type="button" className="wb-footer-gate" onClick={() => activate(liveDocuments.recovery)}>
            <i className={`wb-dot ${systemStatus?.canAcceptNewWork && serverReachable ? 'good' : 'warning'}`} />
            {systemStatus?.canAcceptNewWork && serverReachable ? '允许新采集' : '新采集受限'}</button>
        </>}
      </footer>
      <Dialog open={closeTarget !== null} onClose={cancelClose}>
        <DialogTitle>保存 {closeTarget?.title} 的草稿？</DialogTitle>
        <DialogContent>此测量文档有未保存的更改。</DialogContent>
        <DialogActions>
          <Button disabled={savingOnClose} onClick={cancelClose}>取消关闭</Button>
          <Button disabled={savingOnClose} onClick={() => void finishClose(false)}>放弃更改</Button>
          <Button disabled={savingOnClose} variant="contained" onClick={() => void finishClose(true)}>保存并关闭</Button>
        </DialogActions>
      </Dialog>
    </Box>
  </QueryClientProvider></ThemeProvider>;
}
