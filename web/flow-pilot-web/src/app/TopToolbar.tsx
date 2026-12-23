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

const readingGroupSx = {
  display: 'inline-flex',
  alignItems: 'center',
  gap: { xs: 1.5, lg: 2 },
  '&::before': {
    content: '""',
    width: '1px',
    height: 14,
    bgcolor: 'var(--wb-rule-strong)',
    opacity: 0.55,
    flexShrink: 0,
  },
};

export interface TopToolbarProps {
  collapsed: boolean;
  dark: boolean;
  dense: boolean;
  desktop: boolean;
  offlineWorkflow: boolean;
  runtime: AcquisitionConsole;
  desktopMenu?: ReactNode;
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
  desktopMenu,
  desktopControls,
  onToggleDensity,
  onToggleTheme,
}: TopToolbarProps) {
  const { systemStatus } = runtime;
  const readiness = systemStatus?.deviceHostReadiness;
  const current = systemStatus?.currentInstrument;
  const instrumentState = readiness?.instrumentState;
  const activeOperationId = readiness?.activeOperationId;
  const pendingSpoolChunks = readiness?.pendingSpoolChunks ?? 0;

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
        justifyContent: desktop ? 'flex-start' : 'space-between',
        bgcolor: 'var(--wb-chrome)',
        borderBottom: '1px solid var(--wb-rule)',
        gap: desktop ? 0 : 1.5,
      }}
    >
      <Stack direction="row" sx={{ alignItems: 'center', flex: desktop ? '0 0 auto' : 1, minWidth: 0, height: '100%' }}>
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
              Flow Pilot
            </Typography>
          )}
        </Stack>

        <Stack
          direction="row"
          className="tabular-nums"
          sx={{
            flex: 1,
            minWidth: 0,
            alignItems: 'center',
            gap: { xs: 1.5, lg: 2 },
            whiteSpace: 'nowrap',
            fontSize: 12,
            color: 'var(--wb-muted)',
            overflow: 'hidden',
          }}
        >
          {offlineWorkflow ? (
            <Box sx={readingGroupSx}>
              <span className="wb-pill">模拟环境</span>
            </Box>
          ) : (
            <>
              <Box sx={{ ...readingGroupSx, minWidth: 0 }}>
                <Box component="span" sx={{ display: 'inline-flex', alignItems: 'baseline', gap: 0.75, minWidth: 0 }}>
                  <Box component="span" sx={{ color: 'text.secondary', flexShrink: 0 }}>仪器</Box>
                  <Box
                    component="strong"
                    sx={{
                      color: 'text.primary',
                      fontWeight: 600,
                      fontSize: 13,
                      overflow: 'hidden',
                      textOverflow: 'ellipsis',
                    }}
                  >
                    {current ? current.displayName ?? current.serialNumber : '—'}
                  </Box>
                  {instrumentState && (
                    <Box component="span" sx={{ color: 'text.secondary', display: { xs: 'none', sm: 'inline' } }}>
                      {instrumentState}
                    </Box>
                  )}
                </Box>
              </Box>

              {activeOperationId && (
                <Box sx={{ ...readingGroupSx, display: { xs: 'none', md: 'inline-flex' } }}>
                  <Box component="span" sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.75 }}>
                    <Box component="i" className="wb-dot info" aria-hidden="true" />
                    <Box component="span" sx={{ color: 'text.secondary' }}>活动操作</Box>
                    <Box component="strong" className="wb-mono" sx={{ color: 'text.primary', fontWeight: 500 }}>
                      {activeOperationId}
                    </Box>
                  </Box>
                </Box>
              )}

              {pendingSpoolChunks > 0 && (
                <Box sx={{ ...readingGroupSx, display: { xs: 'none', lg: 'inline-flex' } }}>
                  <Box component="span" sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.75, color: 'var(--wb-warning)' }}>
                    <Box component="i" className="wb-dot warning" aria-hidden="true" />
                    <Box component="span">待传分片</Box>
                    <Box component="strong" sx={{ fontWeight: 600 }}>{pendingSpoolChunks}</Box>
                  </Box>
                </Box>
              )}
            </>
          )}
        </Stack>
      </Stack>

      {desktop && desktopMenu}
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
        <Box
          sx={{
            width: '1px',
            height: 14,
            bgcolor: 'var(--wb-rule-strong)',
            opacity: 0.55,
            display: { xs: 'none', sm: 'block' },
          }}
        />

        <Tooltip title={dense ? '切换为标准密度' : '切换为紧凑密度'} describeChild>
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
            {dense ? '紧凑密度' : '标准密度'}
          </Button>
        </Tooltip>

        <Tooltip title={dark ? '切换浅色主题' : '切换深色主题'}>
          <IconButton
            color="inherit"
            onClick={onToggleTheme}
            aria-label={dark ? '切换浅色主题' : '切换深色主题'}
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
