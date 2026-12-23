import { buttonClasses } from '@mui/material/Button';
import { buttonBaseClasses } from '@mui/material/ButtonBase';
import { inputLabelClasses } from '@mui/material/InputLabel';
import { outlinedInputClasses } from '@mui/material/OutlinedInput';
import { enUS, type Localization } from '@mui/material/locale';
import { createTheme } from '@mui/material/styles';
import { DEFAULT_LOCALE, type AppLocale } from '../shared/i18n';
import { colors, motion, radii, spacing, typography } from '../shared/tokens/designTokens';

const MUI_LOCALES: Record<AppLocale, Localization> = {
  'en-US': enUS,
};

const surfaceDuration = { enter: motion.surfaceEnter.duration, exit: motion.surfaceExit.duration };
const enabledButton = `&:not(.${buttonClasses.disabled})`;

export function createWorkbenchTheme(
  dark: boolean,
  density: keyof typeof spacing.density = 'standard',
  locale: AppLocale = DEFAULT_LOCALE,
) {
  const mode = dark ? 'dark' : 'light';
  const color = colors[mode];
  const sizes = spacing.density[density];
  const inputTypography = density === 'compact' ? typography.bodySm : typography.bodyMd;

  return createTheme({
    formDensity: density,
    palette: {
      mode,
      primary: { main: color.accent, contrastText: color.onAccent },
      background: { default: color.canvas, paper: color.surface },
      text: { primary: color.onSurface, secondary: color.textSecondary },
      divider: color.border,
      action: {
        selected: color.accentSurface,
        hover: mode === 'dark' ? 'rgba(255, 255, 255, 0.06)' : 'rgba(32, 36, 45, 0.04)',
      },
      info: { main: color.status.information },
      success: { main: color.status.positive },
      warning: { main: color.status.caution },
      error: { main: color.status.negative },
    },
    shape: { borderRadius: radii.sm },
    spacing: spacing.sm,
    typography: {
      fontFamily: typography.fontFamily,
      h1: typography.workspaceHeading,
      h2: typography.sectionHeading,
      h3: typography.panelHeading,
      body1: typography.bodyMd,
      body2: typography.bodySm,
      caption: typography.labelSm,
      button: { ...typography.labelMd, textTransform: 'none' },
    },
    motion: { reducedMotion: 'system' },
    transitions: {
      duration: { shortest: motion.stateChange.duration, enteringScreen: surfaceDuration.enter, leavingScreen: surfaceDuration.exit },
      easing: {
        easeInOut: motion.stateChange.timingFunction,
        easeOut: motion.surfaceEnter.timingFunction,
        easeIn: motion.surfaceExit.timingFunction,
      },
    },
    components: {
      MuiButtonBase: {
        styleOverrides: {
          root: {
            [`&.${buttonBaseClasses.focusVisible}`]: {
              outline: `${spacing.focusRing}px solid ${color.focus}`,
              outlineOffset: spacing.focusOffset,
            },
          },
        },
      },
      MuiButton: {
        defaultProps: { disableElevation: true, size: 'small' },
        styleOverrides: {
          sizeSmall: { minHeight: sizes.control, paddingInline: spacing.md },
          root: ({ theme }) => ({
            transition: theme.transitions.create(['background-color', 'border-color', 'color'], {
              duration: motion.stateChange.duration,
              delay: motion.stateChange.delay,
              easing: motion.stateChange.timingFunction,
            }),
            '@media (prefers-reduced-motion: reduce)': { transition: 'none' },
            variants: [
              {
                props: { color: 'primary', variant: 'contained' },
                style: {
                  [enabledButton]: {
                    '@media (hover: hover)': { '&:hover': { backgroundColor: color.accentHover } },
                    '&:active': { backgroundColor: color.accentPressed },
                  },
                },
              },
              {
                props: { color: 'primary', variant: 'outlined' },
                style: {
                  [enabledButton]: {
                    color: color.onSurface,
                    backgroundColor: color.surface,
                    borderColor: color.borderStrong,
                    '@media (hover: hover)': { '&:hover': { backgroundColor: color.surfaceSubtle } },
                  },
                },
              },
              {
                props: { color: 'inherit', variant: 'outlined' },
                style: {
                  [enabledButton]: {
                    color: color.onSurface,
                    backgroundColor: color.surface,
                    borderColor: color.borderStrong,
                    '@media (hover: hover)': { '&:hover': { backgroundColor: color.surfaceSubtle } },
                  },
                },
              },
            ],
          }),
        },
      },
      MuiTextField: { defaultProps: { size: 'small', variant: 'outlined' } },
      MuiInputLabel: {
        styleOverrides: {
          root: {
            [`&.${inputLabelClasses.outlined}.${inputLabelClasses.sizeSmall}:not(.${inputLabelClasses.shrink}):has(+ .${outlinedInputClasses.root} > input)`]: {
              top: sizes.control / 2,
              transform: 'translate(14px, -50%)',
            },
          },
        },
      },
      MuiOutlinedInput: {
        styleOverrides: {
          root: {
            backgroundColor: color.surface,
            [`&:not(.${outlinedInputClasses.error}, .${outlinedInputClasses.disabled}, .${outlinedInputClasses.focused}) .${outlinedInputClasses.notchedOutline}`]: {
              borderColor: color.borderStrong,
            },
          },
          sizeSmall: {
            ...inputTypography,
            [`& > input.${outlinedInputClasses.input}`]: {
              boxSizing: 'border-box',
              height: sizes.control,
              paddingBlock: 0,
            },
          },
        },
      },
      MuiIconButton: {
        defaultProps: { size: 'small' },
        styleOverrides: { root: { borderRadius: radii.sm } },
      },
      MuiTab: { styleOverrides: { root: { borderRadius: radii.none, minHeight: spacing.shell.muiTabMin } } },
      MuiTabs: { styleOverrides: { root: { minHeight: spacing.shell.muiTabMin } } },
      MuiPaper: {
        defaultProps: { elevation: 0 },
        styleOverrides: { root: { backgroundImage: 'none' } },
      },
      MuiMenu: {
        defaultProps: { transitionDuration: surfaceDuration },
        styleOverrides: {
          paper: { borderRadius: radii.menu, border: `1px solid ${color.border}` },
          list: { padding: spacing.xs },
        },
      },
      MuiMenuItem: { styleOverrides: { root: { ...typography.labelMd, minHeight: sizes.menuItem, borderRadius: radii.sm } } },
      MuiDialog: {
        defaultProps: { transitionDuration: surfaceDuration },
        styleOverrides: { paper: { borderRadius: radii.dialog, border: `1px solid ${color.borderStrong}` } },
      },
      MuiDialogTitle: {
        styleOverrides: {
          root: { ...typography.sectionHeading, padding: `${spacing.dialogPadding}px ${spacing.dialogPadding}px ${spacing.sm}px` },
        },
      },
      MuiDialogContent: { styleOverrides: { root: { paddingInline: spacing.dialogPadding } } },
      MuiDialogActions: {
        styleOverrides: { root: { padding: `${spacing.sm}px ${spacing.dialogPadding}px ${spacing.dialogPadding}px` } },
      },
      MuiTooltip: {
        defaultProps: { arrow: true, enterDelay: 300 },
      },
    },
  }, MUI_LOCALES[locale] ?? enUS);
}
