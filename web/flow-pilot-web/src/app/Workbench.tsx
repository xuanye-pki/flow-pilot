import { Activity, Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import CssBaseline from '@mui/material/CssBaseline';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import Snackbar from '@mui/material/Snackbar';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { ThemeProvider } from '@mui/material/styles';
import DarkModeOutlinedIcon from '@mui/icons-material/DarkModeOutlined';
import LightModeOutlinedIcon from '@mui/icons-material/LightModeOutlined';
import WarningAmberOutlinedIcon from '@mui/icons-material/WarningAmberOutlined';
import brandLogoUrl from '../assets/brand-logo.png';
import { QueryClientProvider } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { saveDocumentSession, useDocumentSessions } from '../workbench/sessions/useDocumentSessions';
import { colors, radii, spacing, typography } from '../shared/tokens/designTokens';
import { createWorkbenchTheme } from './theme';
import { liveDocuments, useWorkbenchComposition, type WorkbenchProps } from './workbenchComposition';
import { DesktopChrome, isWailsWindow } from './DesktopChrome';
import { WorkbenchTabStrip } from './WorkbenchTabStrip';
import './workbench.css';

function preference(key: string) {
  try { return localStorage.getItem(`flow-pilot-${key}-v1`); } catch { return null; }
}

function writePreference(key: string, value: string) {
  try { localStorage.setItem(`flow-pilot-${key}-v1`, value); } catch { /* The active session still uses this preference. */ }
}

const textInputTypes = new Set(['text', 'search', 'url', 'tel', 'email', 'password', 'number']);
function hasNativeTextHistory(owner: Element | null): boolean {
  if (owner instanceof HTMLInputElement) return !owner.readOnly && textInputTypes.has(owner.type);
  if (owner instanceof HTMLTextAreaElement) return !owner.readOnly;
  return Boolean(owner?.closest('[contenteditable]:not([contenteditable="false"])'));
}

const signalLabels = { connecting: '连接中', connected: '已连接', reconnecting: '正在重连', disconnected: '已断开' };
const cssPixels = (value: number) => `${value}px`;

export function Workbench({ offlineWorkflow = false, ...clients }: WorkbenchProps) {
  const { query, documents: documentsStore, navigation, workflowDesigner, runtime } =
    useWorkbenchComposition(offlineWorkflow, clients);
  const [dark, setDark] = useState(() => (preference('theme') ?? (offlineWorkflow ? 'dark' : 'light')) === 'dark');
  const [dense, setDense] = useState(() => preference('density') === 'compact');
  const [editorFocusRequest, setEditorFocusRequest] = useState<{ key: string; sequence: number } | null>(null);
  const desktop = isWailsWindow(window.location);
  const canCloseDesktop = () => documentsStore.getState().documents.every(
    ({ session }) => !session || session.closeState() === 'clean',
  );
  const density = dense ? 'compact' : 'standard';
  const theme = useMemo(() => createWorkbenchTheme(dark, density), [dark, density]);
  const color = dark ? colors.dark : colors.light;
  const sizes = spacing.density[density];
  const documents = useStore(documentsStore, (state) => state.documents);
  const active = useStore(documentsStore, (state) => state.active);
  const pinnedKeys = useStore(documentsStore, (state) => state.pinnedKeys);
  const togglePin = useStore(documentsStore, (state) => state.togglePin);
  const {
    activate, requestClose, requestCloseOthers, closeTarget, savingOnClose, finishClose, cancelClose,
    batchNotice, clearBatchNotice,
  } = useDocumentSessions(documentsStore);
  const activateFromTab = useCallback((document: typeof active, restoreEditorFocus = false) => {
    setEditorFocusRequest((previous) => restoreEditorFocus
      ? { key: document.key, sequence: (previous?.sequence ?? 0) + 1 }
      : null);
    activate(document);
  }, [activate]);
  const reopenFromWorkspace = useCallback((document: typeof active) => activateFromTab(document, true), [activateFromTab]);
  const { systemStatus, serverReachable, statusError, realtimeState } = runtime;
  const status = systemStatus?.deviceHostReadiness;
  const current = systemStatus?.currentInstrument;
  const renderExplorer = active.renderExplorer;

  useEffect(() => {
    // Browsers can return focus to body when Undo disables its own toolbar button.
    // Handle commands there too, while leaving focused controls and local editors in charge.
    function handleDocumentShortcut(event: KeyboardEvent) {
      if (event.defaultPrevented || event.isComposing || event.altKey) return;
      const owner = event.target instanceof Element ? event.target : document.activeElement;
      const blocked = closeTarget !== null || Boolean(owner?.closest(
        '[role="dialog"], [role="alertdialog"], [data-document-shortcuts="local"]',
      ));
      const session = active.session;
      if (event.key === 'F5' && (session?.undo || blocked || documentsStore.getState().documents.some(
        ({ key, session: candidate }) => key.startsWith('method:') && candidate && candidate.closeState() !== 'clean',
      ))) {
        // Starting acquisition is separate. Do not refresh away a background method's working copy.
        event.preventDefault();
        return;
      }
      if (!(event.ctrlKey || event.metaKey)) return;
      const key = event.key.toLowerCase();
      if (key === 's' && (session || blocked)) {
        event.preventDefault();
        if (session && !blocked) {
          if (!event.shiftKey) void saveDocumentSession(session);
          else if (!event.repeat) session.requestSaveAs?.();
        }
      } else if (!blocked && !hasNativeTextHistory(owner)) {
        const action = key === 'z' && !event.shiftKey ? session?.undo
          : key === 'y' || (key === 'z' && event.shiftKey) ? session?.redo : undefined;
        if (action) {
          event.preventDefault();
          action();
        }
      }
    }
    window.addEventListener('keydown', handleDocumentShortcut);
    return () => window.removeEventListener('keydown', handleDocumentShortcut);
  }, [active.session, closeTarget, documentsStore]);

  return <ThemeProvider theme={theme}><QueryClientProvider client={query}>
    <CssBaseline enableColorScheme />
    <Box className="wb-shell" data-density={density} lang="zh-CN" sx={{
      '--wb-bg': theme.palette.background.default, '--wb-surface': theme.palette.background.paper,
      '--wb-rule': theme.palette.divider, '--wb-rule-strong': color.borderStrong, '--wb-text': theme.palette.text.primary,
      '--wb-muted': theme.palette.text.secondary, '--wb-accent': theme.palette.primary.main,
      '--wb-chrome': color.chrome, '--wb-subtle': color.surfaceSubtle, '--wb-selection': color.accentSurface,
      '--wb-selection-border': color.accentBorder, '--wb-focus': color.focus,
      '--wb-danger': color.status.negative, '--wb-good': color.status.positive, '--wb-warning': color.status.caution, '--wb-neutral': color.status.neutral,
      '--wb-brand': colors.brand.primary, '--wb-on-brand': colors.brand.onPrimary,
      '--wb-activity': cssPixels(spacing.shell.activityBar), '--wb-navigation': cssPixels(spacing.shell.navigationWidth),
      '--wb-inspector': cssPixels(spacing.shell.inspectorWidth), '--wb-menu': cssPixels(spacing.shell.menuBar),
      '--wb-tabs': cssPixels(spacing.shell.documentTabStrip), '--wb-toolbar': cssPixels(spacing.shell.workspaceToolbar),
      '--wb-status': cssPixels(spacing.shell.statusBar), '--wb-splitter': cssPixels(spacing.shell.splitterLine),
      '--wb-hit-area': cssPixels(spacing.shell.splitterHitArea), '--wb-control': cssPixels(sizes.control),
      '--wb-panel-header': cssPixels(sizes.panelHeader), '--wb-form-gap': cssPixels(sizes.formGap),
      '--wb-inset': cssPixels(spacing.panelPadding), '--wb-workspace-inset': cssPixels(spacing.workspacePadding),
      '--wb-radius': cssPixels(radii.sm),
      '--wb-focus-ring': cssPixels(spacing.focusRing), '--wb-focus-offset': cssPixels(spacing.focusOffset),
      '--wb-activity-icon': cssPixels(spacing.icons.activity), '--wb-toolbar-icon': cssPixels(spacing.icons.toolbar),
      '--wb-tab-icon': cssPixels(spacing.icons.tab), '--wb-mono-font': typography.code.fontFamily,
      '--wb-space-xs': cssPixels(spacing.xs), '--wb-space-sm': cssPixels(spacing.sm),
      '--wb-label-sm-size': cssPixels(typography.labelSm.fontSize),
      '--wb-tab-min': cssPixels(spacing.documentTab.minWidth),
      '--wb-tab-max': cssPixels(spacing.documentTab.maxWidth),
      '--wb-tab-pinned-max': cssPixels(spacing.documentTab.pinnedMaxWidth),
      '--wb-tab-scroll-btn': cssPixels(spacing.documentTab.scrollButtonWidth),
      '--wb-tab-fade': cssPixels(spacing.documentTab.fadeWidth),
      '--wb-tab-menu-btn': cssPixels(spacing.documentTab.menuButtonHeight),
      '--wb-tab-action': cssPixels(spacing.documentTab.iconButtonSize),
      colorScheme: theme.palette.mode,
    }}>
      <header className="wb-top" data-desktop={desktop || undefined}>
        <div className="wb-brand"><span className="wb-mark"><img src={brandLogoUrl} alt="" aria-hidden="true" /></span><strong>Flow Pilot</strong><span className="wb-separator" /><span>光谱工作站</span></div>
        {desktop && <DesktopChrome area="menu"
          save={active.session ? async () => { if (active.session) await saveDocumentSession(active.session); } : undefined}
          closeDocument={() => requestClose(active)}
          canClose={canCloseDesktop}
          view={navigation.map(({ document }) => ({
            label: document.title, run: () => activate(document),
          }))} />}
        {desktop && <div className="wb-desktop-drag" aria-hidden="true" />}
        <div className="wb-top-actions">
          {offlineWorkflow && <span className="wb-pill">模拟环境</span>}
          <Button color="inherit" onClick={() => { setDense(!dense); writePreference('density', dense ? 'standard' : 'compact'); }}
            aria-pressed={dense}>{dense ? '紧凑密度' : '标准密度'}</Button>
          <IconButton color="inherit" onClick={() => { setDark(!dark); writePreference('theme', dark ? 'light' : 'dark'); }}
            aria-label={dark ? '切换浅色主题' : '切换深色主题'}>{dark ? <LightModeOutlinedIcon /> : <DarkModeOutlinedIcon />}</IconButton>
        </div>
        {desktop && <DesktopChrome area="controls" canClose={canCloseDesktop} />}
      </header>
      <nav className="wb-activity" aria-label="工作台活动栏">
        {navigation.map(({ document, icon: Icon }) => (
          <Tooltip key={document.key} title={document.title} placement="right" disableInteractive>
            <IconButton aria-label={document === workflowDesigner ? `打开${document.title}` : `打开 ${document.title}`}
              aria-pressed={active.navigationKey === document.navigationKey}
              onClick={() => activate(document)}><Icon /></IconButton>
          </Tooltip>
        ))}
      </nav>
      {renderExplorer && <aside className="wb-side" aria-label="工作区导航">
        <Suspense fallback={<p className="wb-empty" aria-busy="true">正在打开资源…</p>}>{renderExplorer()}</Suspense>
      </aside>}
      <main className="wb-sheet">
        <WorkbenchTabStrip
          documents={documents}
          activeKey={active.key}
          pinnedKeys={pinnedKeys}
          onActivate={activateFromTab}
          onClose={(document) => void requestClose(document)}
          onTogglePin={togglePin}
          onCloseOthers={(keepKey) => void requestCloseOthers(keepKey)}
        />
        {documents.map((document) => {
          const { key } = document;
          const visible = key === active.key;
          return <Activity key={key} mode={visible ? 'visible' : 'hidden'}>
            <div id={`panel-${key}`} role="tabpanel" aria-labelledby={`tab-${key}`} className="wb-document">
              <Suspense fallback={<div className="wb-workspace" aria-busy="true">正在打开文档…</div>}>
                {document.render({
                  runtime, dense, visible,
                  editorFocusRequest: editorFocusRequest?.key === key ? editorFocusRequest.sequence : undefined,
                  openDocument: reopenFromWorkspace,
                })}
              </Suspense>
            </div>
          </Activity>;
        })}
      </main>
      <footer className="wb-footer" aria-label="工作台状态">
        {offlineWorkflow ? <span><i className="wb-dot warning" /> 模拟数据 · 无仪器连接</span> : <>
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
      <Dialog open={closeTarget !== null} onClose={() => { if (!savingOnClose) cancelClose(); }} fullWidth maxWidth={false}
        aria-labelledby="dirty-close-dialog-title"
        slotProps={{ paper: { sx: { maxWidth: 480, border: `1px solid ${color.borderStrong}` } } }}>
        <DialogTitle id="dirty-close-dialog-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
          <WarningAmberOutlinedIcon color="warning" fontSize="small" />
          保存 {closeTarget?.title} 的草稿？
        </DialogTitle>
        <DialogContent>
          <Stack spacing={1.5}>
            <Typography variant="body2">
              目标文档 <strong>{closeTarget?.title}</strong> 有未保存的更改。
            </Typography>
            <Box
              sx={{
                p: 1.5,
                bgcolor: 'var(--wb-subtle)',
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
              }}
            >
              <Typography variant="caption" component="div" sx={{ fontWeight: 600, mb: 0.5 }}>
                操作后果说明
              </Typography>
              <Box component="ul" sx={{ m: 0, pl: 2.25, color: 'text.secondary', typography: 'body2' }}>
                <li>保存草稿仅保存当前编辑草稿，不会触发发布版本或启动仪器采集。</li>
                <li>关闭标签页不会停止正在进行的仪器采集或工作流实例。</li>
              </Box>
            </Box>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button sx={{ marginInlineEnd: 'auto' }} disabled={savingOnClose} onClick={cancelClose}>取消关闭</Button>
          <Button variant="outlined" color="error" disabled={savingOnClose} onClick={() => void finishClose(false)}>放弃更改</Button>
          <Button disabled={savingOnClose} variant="contained" onClick={() => void finishClose(true)}>保存并关闭</Button>
        </DialogActions>
      </Dialog>
      <Snackbar
        open={Boolean(batchNotice)}
        autoHideDuration={5000}
        onClose={clearBatchNotice}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}
      >
        <Alert severity="info" onClose={clearBatchNotice}>{batchNotice}</Alert>
      </Snackbar>
    </Box>
  </QueryClientProvider></ThemeProvider>;
}
