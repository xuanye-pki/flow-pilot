import { Activity, Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import { Trans, useTranslation } from 'react-i18next';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import CssBaseline from '@mui/material/CssBaseline';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import GlobalStyles from '@mui/material/GlobalStyles';
import Snackbar from '@mui/material/Snackbar';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { ThemeProvider } from '@mui/material/styles';
import WarningAmberOutlinedIcon from '@mui/icons-material/WarningAmberOutlined';
import { createWorkbenchQueryClient } from '../infrastructure/query/queryClient';
import { QueryClientProvider } from '@tanstack/react-query';
import { useStore } from 'zustand';
import { SystemSidebar } from '../workbench/navigation/SystemSidebar';
import { saveDocumentSession, useDocumentSessions } from '../workbench/sessions/useDocumentSessions';
import { colors, radii, spacing, typography } from '../shared/tokens/designTokens';
import { BottomStatusBar } from './BottomStatusBar';
import { createWorkbenchTheme } from './theme';
import { TopToolbar } from './TopToolbar';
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

const cssPixels = (value: number) => `${value}px`;

export function Workbench({ offlineWorkflow = false, ...clients }: WorkbenchProps) {
  const [query] = useState(() => createWorkbenchQueryClient());
  return (
    <QueryClientProvider client={query}>
      <WorkbenchShell query={query} offlineWorkflow={offlineWorkflow} {...clients} />
    </QueryClientProvider>
  );
}

function WorkbenchShell({
  query,
  offlineWorkflow = false,
  ...clients
}: WorkbenchProps & { query: ReturnType<typeof createWorkbenchQueryClient> }) {
  const { t, i18n } = useTranslation('shell');
  const { documents: documentsStore, navigationGroups, runtime } =
    useWorkbenchComposition(offlineWorkflow, clients, query);
  const [dark, setDark] = useState(() => (preference('theme') ?? (offlineWorkflow ? 'dark' : 'light')) === 'dark');
  const [dense, setDense] = useState(() => preference('density') === 'compact');
  const [sidebarCollapsed, setSidebarCollapsed] = useState(() => preference('sidebar-collapsed') === 'true');
  const [editorFocusRequest, setEditorFocusRequest] = useState<{ key: string; sequence: number } | null>(null);
  const desktop = isWailsWindow(window.location);
  const canCloseDesktop = () => documentsStore.getState().documents.every(
    ({ session }) => !session || session.closeState() === 'clean',
  );
  const density = dense ? 'compact' : 'standard';
  const mode = dark ? 'dark' : 'light';
  const theme = useMemo(() => createWorkbenchTheme(dark, density), [dark, density]);
  const color = colors[mode];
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
  const openInstruments = useCallback(() => activate(liveDocuments.instruments), [activate]);
  const openRecovery = useCallback(() => activate(liveDocuments.recovery), [activate]);
  const toggleSidebar = useCallback(() => {
    setSidebarCollapsed((prev) => {
      const next = !prev;
      writePreference('sidebar-collapsed', String(next));
      return next;
    });
  }, []);
  const toggleDensity = useCallback(() => {
    setDense((prev) => {
      const next = !prev;
      writePreference('density', next ? 'compact' : 'standard');
      return next;
    });
  }, []);
  const toggleTheme = useCallback(() => {
    setDark((prev) => {
      const next = !prev;
      writePreference('theme', next ? 'dark' : 'light');
      return next;
    });
  }, []);
  const renderExplorer = active.renderExplorer;

  const wbCssVars = useMemo(() => ({
    '--wb-bg': color.canvas,
    '--wb-surface': color.surface,
    '--wb-rule': color.border,
    '--wb-rule-header': 'color-mix(in srgb, var(--wb-rule) 85%, var(--wb-surface))',
    '--wb-rule-subtle': 'color-mix(in srgb, var(--wb-rule) 65%, var(--wb-surface))',
    '--wb-rule-strong': color.borderStrong,
    '--wb-text': color.onSurface,
    '--wb-muted': color.textSecondary,
    '--wb-accent': color.accent,
    '--wb-accent-hover': color.accentHover,
    '--wb-on-accent': color.onAccent,
    '--wb-chrome': color.chrome,
    '--wb-subtle': color.surfaceSubtle,
    '--wb-selection': color.accentSurface,
    '--wb-selection-border': color.accentBorder,
    '--wb-focus': color.focus,
    '--wb-danger': color.status.negative,
    '--wb-good': color.status.positive,
    '--wb-warning': color.status.caution,
    '--wb-info': color.status.information,
    '--wb-neutral': color.status.neutral,
    '--wb-good-bg': color.statusSurface.positive,
    '--wb-warning-bg': color.statusSurface.caution,
    '--wb-danger-bg': color.statusSurface.negative,
    '--wb-info-bg': color.statusSurface.information,
    '--wb-neutral-bg': color.statusSurface.neutral,
    '--wb-brand': colors.brand.primary,
    '--wb-on-brand': colors.brand.onPrimary,
    '--wb-scrollbar-thumb': color.borderStrong,
    '--wb-scrollbar-track': color.canvas,
    '--wb-activity': cssPixels(spacing.shell.activityBar),
    '--wb-sidebar-expanded': cssPixels(spacing.shell.sidebarExpanded),
    '--wb-navigation': cssPixels(spacing.shell.navigationWidth),
    '--wb-inspector': cssPixels(spacing.shell.inspectorWidth),
    '--wb-menu': cssPixels(spacing.shell.menuBar),
    '--wb-toolbar-top': cssPixels(spacing.shell.globalToolbar),
    '--wb-tabs': cssPixels(spacing.shell.documentTabStrip),
    '--wb-toolbar': cssPixels(spacing.shell.workspaceToolbar),
    '--wb-status': cssPixels(spacing.shell.statusBar),
    '--wb-splitter': cssPixels(spacing.shell.splitterLine),
    '--wb-hit-area': cssPixels(spacing.shell.splitterHitArea),
    '--wb-control': cssPixels(sizes.control),
    '--wb-tree-row': cssPixels(sizes.treeRow),
    '--wb-panel-header': cssPixels(sizes.panelHeader),
    '--wb-form-gap': cssPixels(sizes.formGap),
    '--wb-label-gap': cssPixels(sizes.labelGap),
    '--wb-field-gap': cssPixels(sizes.fieldGap),
    '--wb-card-pad': cssPixels(sizes.cardPadding),
    '--wb-inset': cssPixels(spacing.panelPadding),
    '--wb-workspace-inset': cssPixels(spacing.workspacePadding),
    '--wb-radius': cssPixels(radii.sm),
    '--wb-radius-panel': cssPixels(radii.panel),
    '--wb-focus-ring': cssPixels(spacing.focusRing),
    '--wb-focus-offset': cssPixels(spacing.focusOffset),
    '--wb-activity-icon': cssPixels(spacing.icons.activity),
    '--wb-toolbar-icon': cssPixels(spacing.icons.toolbar),
    '--wb-tab-icon': cssPixels(spacing.icons.tab),
    '--wb-mono-font': typography.code.fontFamily,
    '--wb-space-xs': cssPixels(spacing.xs),
    '--wb-space-sm': cssPixels(spacing.sm),
    '--wb-label-sm-size': cssPixels(typography.labelSm.fontSize),
    '--wb-tab-min': cssPixels(spacing.documentTab.minWidth),
    '--wb-tab-max': cssPixels(spacing.documentTab.maxWidth),
    '--wb-tab-pinned-max': cssPixels(spacing.documentTab.pinnedMaxWidth),
    '--wb-tab-scroll-btn': cssPixels(spacing.documentTab.scrollButtonWidth),
    '--wb-tab-fade': cssPixels(spacing.documentTab.fadeWidth),
    '--wb-tab-menu-btn': cssPixels(spacing.documentTab.menuButtonHeight),
    '--wb-tab-action': cssPixels(spacing.documentTab.iconButtonSize),
  }), [color, sizes]);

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
      if (key === 'b' && !event.shiftKey) {
        event.preventDefault();
        toggleSidebar();
      } else if (key === 's' && (session || blocked)) {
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
  }, [active.session, closeTarget, documentsStore, toggleSidebar]);

  return <ThemeProvider theme={theme}>
    <CssBaseline enableColorScheme />
    <GlobalStyles styles={{ ':root': { ...wbCssVars, colorScheme: mode } }} />
    <Box className="wb-shell" data-density={density} data-theme={mode} lang={i18n.language} sx={{ colorScheme: mode }}>
      <TopToolbar
        collapsed={sidebarCollapsed}
        dark={dark}
        dense={dense}
        desktop={desktop}
        offlineWorkflow={offlineWorkflow}
        runtime={runtime}
        onToggleDensity={toggleDensity}
        onToggleTheme={toggleTheme}
        desktopControls={desktop ? <DesktopChrome canClose={canCloseDesktop} /> : undefined}
      />
      <div className="wb-body">
        <SystemSidebar
          groups={navigationGroups}
          activeNavigationKey={active.navigationKey}
          collapsed={sidebarCollapsed}
          density={density}
          onActivate={activate}
          onToggleCollapse={toggleSidebar}
        />
        {renderExplorer && <aside className="wb-side" aria-label={t('nav.explorerAriaLabel')}>
          <Suspense fallback={<p className="wb-empty" aria-busy="true">{t('loading.explorer')}</p>}>{renderExplorer()}</Suspense>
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
                <Suspense fallback={<div className="wb-workspace" aria-busy="true">{t('loading.document')}</div>}>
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
      </div>
      <BottomStatusBar
        activeTitle={active.title}
        hasActiveSession={Boolean(active.session)}
        offlineWorkflow={offlineWorkflow}
        runtime={runtime}
        onOpenInstruments={openInstruments}
        onOpenRecovery={openRecovery}
      />
      <Dialog open={closeTarget !== null} onClose={() => { if (!savingOnClose) cancelClose(); }} fullWidth maxWidth={false}
        aria-labelledby="dirty-close-dialog-title"
        slotProps={{ paper: { sx: { maxWidth: 480, border: `1px solid ${color.borderStrong}` } } }}>
        <DialogTitle id="dirty-close-dialog-title" sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
          <WarningAmberOutlinedIcon color="warning" fontSize="small" />
          {t('closeDialog.title', { title: closeTarget?.title ?? '' })}
        </DialogTitle>
        <DialogContent>
          <Stack spacing={1.5}>
            <Typography variant="body2">
              <Trans
                t={t}
                i18nKey="closeDialog.body"
                values={{ title: closeTarget?.title ?? '' }}
                components={{ 1: <strong /> }}
              />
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
                {t('closeDialog.consequencesHeading')}
              </Typography>
              <Box component="ul" sx={{ m: 0, pl: 2.25, color: 'text.secondary', typography: 'body2' }}>
                <li>{t('closeDialog.consequenceSave')}</li>
                <li>{t('closeDialog.consequenceClose')}</li>
              </Box>
            </Box>
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button sx={{ marginInlineEnd: 'auto' }} disabled={savingOnClose} onClick={cancelClose}>{t('closeDialog.cancel')}</Button>
          <Button variant="outlined" color="error" disabled={savingOnClose} onClick={() => void finishClose(false)}>{t('closeDialog.discard')}</Button>
          <Button disabled={savingOnClose} variant="contained" onClick={() => void finishClose(true)}>{t('closeDialog.saveAndClose')}</Button>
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
  </ThemeProvider>;
}
