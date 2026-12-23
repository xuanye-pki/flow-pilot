import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { Moon, Sun } from 'lucide-react';
import type { ReactNode } from 'react';
import brandLogoUrl from '../assets/brand-logo.png';
import type { AcquisitionConsole } from '../features/measurement/AcquisitionWorkspaces';
import { spacing } from '../shared/tokens/designTokens';
import { TelemetryReadings } from './TelemetryReadings';

export interface TopToolbarProps {
  collapsed: boolean;
  dark: boolean;
  dense: boolean;
  desktop: boolean;
  offlineWorkflow: boolean;
  runtime: AcquisitionConsole;
  desktopControls?: ReactNode;
  onToggleDensity: () => void;
  onToggleTheme: () => void;
}

export function TopToolbar({
  collapsed,
  dark,
  dense,
  desktop,
  offlineWorkflow,
  runtime,
  desktopControls,
  onToggleDensity,
  onToggleTheme,
}: TopToolbarProps) {
  const { t } = useTranslation('shell');
  const { systemStatus, instrumentTelemetry, serverReachable, realtimeState } = runtime;
  const readiness = systemStatus?.deviceHostReadiness;
  const telemetryConnected =
    !offlineWorkflow &&
    serverReachable &&
    realtimeState === 'connected' &&
    readiness?.instrumentLinkState === 'CONNECTED';

  return (
    <Box
      component="header"
      className="wb-top"
      data-desktop={desktop || undefined}
      sx={{
        height: 'var(--wb-toolbar-top)',
        flexShrink: 0,
        pr: desktop ? 0 : 'var(--wb-inset)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        bgcolor: 'var(--wb-chrome)',
        borderBottom: '1px solid var(--wb-rule)',
        gap: desktop ? 0 : 1.5,
      }}
    >
      <Stack direction="row" sx={{ alignItems: 'center', flex: 1, minWidth: 0, height: '100%' }}>
        <Stack
          direction="row"
          spacing={collapsed ? 0 : 1}
          className="wb-brand"
          sx={{
            alignItems: 'center',
            justifyContent: collapsed ? 'center' : 'flex-start',
            flexShrink: 0,
            width: collapsed ? spacing.shell.activityBar : spacing.shell.sidebarExpanded,
            pl: collapsed ? 0 : 'var(--wb-inset)',
            pr: collapsed ? 0 : 1,
            overflow: 'hidden',
            whiteSpace: 'nowrap',
            '@media (max-width: 679px)': {
              width: spacing.shell.activityBar,
              justifyContent: 'center',
              px: 0,
            },
          }}
        >
          <span className="wb-mark">
            <img src={brandLogoUrl} alt="" aria-hidden="true" />
          </span>
          {!collapsed && (
            <Typography
              component="strong"
              variant="subtitle1"
              noWrap
              sx={{
                fontSize: 14,
                fontWeight: 600,
                color: 'var(--wb-text)',
                '@media (max-width: 679px)': { display: 'none' },
              }}
            >
              {t('brand.name')}
            </Typography>
          )}
        </Stack>

        <TelemetryReadings telemetry={instrumentTelemetry} connected={telemetryConnected} />
      </Stack>

      {desktop && <div className="wb-desktop-drag" aria-hidden="true" />}

      <Stack
        direction="row"
        spacing={1}
        className="wb-top-actions"
        sx={{
          alignItems: 'center',
          flexShrink: 0,
          pr: desktop ? 1 : 0,
        }}
      >
        {offlineWorkflow && <span className="wb-pill">{t('toolbar.mockEnvironment')}</span>}
        <Box
          sx={{
            width: '1px',
            height: 14,
            bgcolor: 'var(--wb-rule-strong)',
            opacity: 0.55,
            display: { xs: 'none', sm: 'block' },
          }}
        />

        <Tooltip title={dense ? t('toolbar.switchToStandard') : t('toolbar.switchToCompact')} describeChild>
          <Button
            color="inherit"
            onClick={onToggleDensity}
            aria-pressed={dense}
            sx={{
              minHeight: 24,
              height: 24,
              px: 1,
              fontSize: 12,
              whiteSpace: 'nowrap',
              color: dense ? 'primary.main' : 'text.primary',
              bgcolor: dense ? 'var(--wb-selection)' : 'transparent',
            }}
          >
            {dense ? t('toolbar.densityCompact') : t('toolbar.densityStandard')}
          </Button>
        </Tooltip>

        <Tooltip title={dark ? t('toolbar.switchToLight') : t('toolbar.switchToDark')}>
          <IconButton
            color="inherit"
            onClick={onToggleTheme}
            aria-label={dark ? t('toolbar.switchToLight') : t('toolbar.switchToDark')}
            sx={{ color: 'var(--wb-text)' }}
          >
            {dark ? <Sun size={16} aria-hidden="true" /> : <Moon size={16} aria-hidden="true" />}
          </IconButton>
        </Tooltip>
      </Stack>

      {desktop && desktopControls}
    </Box>
  );
}
