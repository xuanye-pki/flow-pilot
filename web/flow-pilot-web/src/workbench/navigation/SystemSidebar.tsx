import { useTranslation } from 'react-i18next';
import Box from '@mui/material/Box';
import Divider from '@mui/material/Divider';
import IconButton from '@mui/material/IconButton';
import List from '@mui/material/List';
import ListItemButton from '@mui/material/ListItemButton';
import ListItemIcon from '@mui/material/ListItemIcon';
import ListItemText from '@mui/material/ListItemText';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { PanelLeftClose, PanelLeftOpen, type LucideIcon } from 'lucide-react';
import { spacing, type DensityMode } from '../../shared/tokens/designTokens';

export interface SystemNavGroup<TDocument extends { key: string; title: string; navigationKey: string }> {
  id: string;
  title: string;
  items: {
    document: TDocument;
    icon: LucideIcon;
    accessibleName: string;
  }[];
}

export interface SystemSidebarProps<TDocument extends { key: string; title: string; navigationKey: string }> {
  groups: SystemNavGroup<TDocument>[];
  activeNavigationKey: string;
  collapsed: boolean;
  density: DensityMode;
  onActivate: (document: TDocument) => void;
  onToggleCollapse: () => void;
}

export function SystemSidebar<TDocument extends { key: string; title: string; navigationKey: string }>({
  groups,
  activeNavigationKey,
  collapsed,
  density,
  onActivate,
  onToggleCollapse,
}: SystemSidebarProps<TDocument>) {
  const { t } = useTranslation('shell');
  const rowHeight = collapsed ? 36 : spacing.density[density].treeRow + 4;
  const iconSize = collapsed ? spacing.icons.activity : spacing.icons.toolbar;
  const visibleGroups = groups.filter((group) => group.items.length > 0);

  return (
    <Box
      component="nav"
      className="wb-sidebar"
      aria-label={t('nav.activityBarAriaLabel')}
      data-collapsed={collapsed || undefined}
      sx={{
        width: collapsed ? spacing.shell.activityBar : spacing.shell.sidebarExpanded,
        flexShrink: 0,
        height: '100%',
        bgcolor: 'var(--wb-chrome)',
        color: 'var(--wb-text)',
        borderInlineEnd: '1px solid var(--wb-rule)',
        display: 'flex',
        flexDirection: 'column',
        overflow: 'hidden',
      }}
    >
      <Box sx={{ flex: 1, overflowY: 'auto', overflowX: 'hidden', py: 1, px: collapsed ? 0.75 : 1 }}>
        {visibleGroups.map((group, groupIndex) => (
          <Box key={group.id} sx={{ mb: collapsed ? 0.75 : 1.25 }}>
            {!collapsed ? (
              <Typography
                variant="caption"
                sx={{
                  display: 'block',
                  px: 1,
                  py: 0.5,
                  fontWeight: 600,
                  color: 'var(--wb-muted)',
                  whiteSpace: 'nowrap',
                }}
              >
                {group.title}
              </Typography>
            ) : groupIndex > 0 ? (
              <Divider sx={{ borderColor: 'var(--wb-rule)', my: 0.75, mx: 0.5 }} />
            ) : null}

            <List component="div" dense disablePadding>
              {group.items.map(({ document, icon: Icon, accessibleName }) => {
                const selected = activeNavigationKey === document.navigationKey;
                const button = (
                  <ListItemButton
                    key={document.key}
                    component="button"
                    type="button"
                    selected={selected}
                    aria-label={accessibleName}
                    aria-pressed={selected}
                    onClick={() => onActivate(document)}
                    sx={{
                      width: '100%',
                      position: 'relative',
                      minHeight: rowHeight,
                      px: collapsed ? 0 : 1,
                      justifyContent: collapsed ? 'center' : 'flex-start',
                      borderRadius: 'var(--wb-radius)',
                      mb: 0.25,
                      border: 0,
                      textAlign: 'left',
                      color: selected ? 'var(--wb-accent)' : 'var(--wb-muted)',
                      bgcolor: selected ? 'var(--wb-selection)' : 'transparent',
                      '&:hover': {
                        bgcolor: selected ? 'var(--wb-selection)' : 'action.hover',
                        color: selected ? 'var(--wb-accent)' : 'var(--wb-text)',
                      },
                      '&.Mui-selected': {
                        bgcolor: 'var(--wb-selection)',
                        color: 'var(--wb-accent)',
                        '&:hover': { bgcolor: 'var(--wb-selection)' },
                      },
                    }}
                  >
                    <ListItemIcon
                      sx={{
                        minWidth: collapsed ? 0 : 26,
                        color: 'inherit',
                        justifyContent: 'center',
                      }}
                    >
                      <Icon size={iconSize} strokeWidth={1.75} aria-hidden="true" />
                    </ListItemIcon>
                    {!collapsed && (
                      <ListItemText
                        primary={document.title}
                        slotProps={{
                          primary: {
                            noWrap: true,
                            sx: {
                              fontSize: 13,
                              lineHeight: '18px',
                              fontWeight: selected ? 600 : 500,
                              color: selected ? 'var(--wb-accent)' : 'var(--wb-text)',
                            },
                          },
                        }}
                      />
                    )}
                  </ListItemButton>
                );

                return collapsed ? (
                  <Tooltip key={document.key} title={document.title} placement="right" disableInteractive>
                    {button}
                  </Tooltip>
                ) : (
                  button
                );
              })}
            </List>
          </Box>
        ))}
      </Box>

      <Box
        sx={{
          p: 0.75,
          borderTop: '1px solid var(--wb-rule)',
          display: 'flex',
          alignItems: 'center',
          justifyContent: collapsed ? 'center' : 'space-between',
          flexShrink: 0,
        }}
      >
        {!collapsed && (
          <Typography variant="caption" noWrap sx={{ pl: 1, color: 'var(--wb-muted)' }}>
            {t('nav.collapseHint')}
          </Typography>
        )}
        <Tooltip title={collapsed ? t('nav.expandTooltip') : t('nav.collapseTooltip')} placement="right" disableInteractive>
          <IconButton
            size="small"
            onClick={onToggleCollapse}
            aria-label={collapsed ? t('nav.expandAriaLabel') : t('nav.collapseAriaLabel')}
            sx={{ color: 'var(--wb-muted)', '&:hover': { color: 'var(--wb-text)' } }}
          >
            {collapsed ? <PanelLeftOpen size={16} aria-hidden="true" /> : <PanelLeftClose size={16} aria-hidden="true" />}
          </IconButton>
        </Tooltip>
      </Box>
    </Box>
  );
}
