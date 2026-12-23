import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import type { AcquisitionConsole } from '../features/measurement/AcquisitionWorkspaces';

const signalLabelKeys = {
  connecting: 'statusBar.signalConnecting',
  connected: 'statusBar.signalConnected',
  reconnecting: 'statusBar.signalReconnecting',
  disconnected: 'statusBar.signalDisconnected',
} as const;

export interface BottomStatusBarProps {
  activeTitle: string;
  hasActiveSession: boolean;
  offlineWorkflow: boolean;
  runtime: AcquisitionConsole;
  onOpenInstruments: () => void;
  onOpenRecovery: () => void;
}

export function BottomStatusBar({
  activeTitle,
  hasActiveSession,
  offlineWorkflow,
  runtime,
  onOpenInstruments,
  onOpenRecovery,
}: BottomStatusBarProps) {
  const { t } = useTranslation('shell');
  const { systemStatus, serverReachable, statusError, realtimeState } = runtime;
  const readiness = systemStatus?.deviceHostReadiness;
  const current = systemStatus?.currentInstrument;
  const serverOk = serverReachable && !statusError && Boolean(systemStatus);
  const canAcceptNewWork = Boolean(systemStatus?.canAcceptNewWork && serverReachable);
  const instrumentConnected = readiness?.instrumentLinkState === 'CONNECTED';

  return (
    <Box
      component="footer"
      className="wb-footer"
      aria-label={t('statusBar.ariaLabel')}
      sx={{
        height: 'var(--wb-status)',
        flexShrink: 0,
        px: 'var(--wb-inset)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 2,
        bgcolor: 'var(--wb-surface)',
        borderTop: '1px solid var(--wb-rule)',
        color: 'var(--wb-muted)',
        fontSize: 12,
        lineHeight: '18px',
        overflow: 'auto hidden',
        whiteSpace: 'nowrap',
      }}
    >
      <Stack direction="row" spacing={1.5} sx={{ alignItems: 'center', minWidth: 0, overflow: 'hidden' }}>
        {offlineWorkflow ? (
          <Box component="span" sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.75 }}>
            <Box component="i" className="wb-dot warning" aria-hidden="true" />
            {t('statusBar.mockData')}
          </Box>
        ) : (
          <Typography variant="body2" noWrap sx={{ color: 'inherit' }}>
            {activeTitle}
          </Typography>
        )}
        <Typography variant="body2" noWrap sx={{ color: 'inherit', display: { xs: 'none', lg: 'block' } }}>
          {hasActiveSession ? t('statusBar.shortcutsWithSession') : t('statusBar.shortcutsDefault')}
        </Typography>
      </Stack>

      {!offlineWorkflow && (
        <Stack direction="row" spacing={2} className="tabular-nums" sx={{ alignItems: 'center', flexShrink: 0 }}>
          <button type="button" onClick={onOpenRecovery}>
            <i className={`wb-dot ${serverOk ? 'good' : 'warning'}`} aria-hidden="true" />
            {t('statusBar.serverStatus', { state: serverOk ? t('statusBar.serverOk') : t('statusBar.serverCheck') })}
          </button>
          <button type="button" onClick={onOpenRecovery}>
            <i className={`wb-dot ${realtimeState === 'connected' ? 'good' : 'warning'}`} aria-hidden="true" />
            {t('statusBar.signalRStatus', { state: t(signalLabelKeys[realtimeState]) })}
          </button>
          <button type="button" onClick={onOpenRecovery}>
            <i className={`wb-dot ${canAcceptNewWork ? 'good' : 'warning'}`} aria-hidden="true" />
            {canAcceptNewWork ? t('statusBar.acceptingWork') : t('statusBar.workRestricted')}
          </button>
          <button
            type="button"
            className="wb-footer-instrument"
            onClick={onOpenInstruments}
          >
            <i className={`wb-dot ${instrumentConnected ? 'good' : 'warning'}`} aria-hidden="true" />
            <span>
              <strong style={{ color: 'var(--wb-text)', fontWeight: 600 }}>
                {current ? current.displayName ?? current.serialNumber : t('statusBar.noInstrument')}
              </strong>
              {current?.displayName && (
                <>
                  {' '}
                  <span style={{ color: 'var(--wb-muted)' }}>· {current.serialNumber}</span>
                </>
              )}
            </span>
          </button>
        </Stack>
      )}
    </Box>
  );
}
