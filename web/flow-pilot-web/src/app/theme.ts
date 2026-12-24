import { buttonClasses } from '@mui/material/Button';
import { buttonBaseClasses } from '@mui/material/ButtonBase';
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
      primary: {
        main: color.accent,
        dark: color.accentHover,
        contrastText: color.onAccent,
      },
      secondary: {
        main: color.textSecondary,
      },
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
      fontSize: 13,
      h1: typography.workspaceHeading,
      h2: typography.sectionHeading,
      h3: typography.panelHeading,
      h6: typography.sectionHeading,
      subtitle1: typography.panelHeading,
      subtitle2: { ...typography.labelMd, fontWeight: 600 },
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
            borderRadius: radii.sm,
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
      MuiIconButton: {
        defaultProps: { size: 'small' },
        styleOverrides: { root: { borderRadius: radii.sm } },
      },
      MuiTextField: { defaultProps: { size: 'small', variant: 'outlined' } },
      MuiFormLabel: {
        styleOverrides: {
          root: {
            ...typography.labelSm,
            minHeight: typography.bodySm.lineHeight,
            overflowWrap: 'anywhere',
            color: color.textSecondary,
            '&.Mui-focused, .wb-field:focus-within &:not(.Mui-disabled)': { color: color.onSurface },
            '&&.Mui-error': { color: color.status.negative },
          },
          asterisk: { color: color.status.negative },
        },
      },
      MuiInputLabel: {
        defaultProps: { shrink: true },
        styleOverrides: {
          outlined: {
            position: 'static',
            transform: 'none',
            maxWidth: '100%',
            whiteSpace: 'normal',
            marginBottom: sizes.labelGap,
          },
        },
      },
      MuiFormHelperText: {
        styleOverrides: {
          root: {
            ...typography.bodySm,
            margin: `${sizes.labelGap}px 0 0`,
            overflowWrap: 'anywhere',
            '&.Mui-error': {
              color: color.status.negative,
              fontWeight: typography.labelSm.fontWeight,
              paddingInlineStart: spacing.lg,
              position: 'relative',
              '&::before': {
                content: '"!"',
                position: 'absolute',
                insetInlineStart: 0,
                top: spacing.xxs,
                width: spacing.md,
                lineHeight: `${spacing.md}px`,
                border: '1px solid currentColor',
                borderRadius: '50%',
                textAlign: 'center',
              },
            },
          },
        },
      },
      MuiOutlinedInput: {
        styleOverrides: {
          root: ({ theme }) => ({
            borderRadius: radii.sm,
            backgroundColor: color.surface,
            transition: theme.transitions.create(['border-color', 'background-color', 'box-shadow'], {
              duration: motion.stateChange.duration,
              delay: motion.stateChange.delay,
              easing: motion.stateChange.timingFunction,
            }),
            '@media (prefers-reduced-motion: reduce)': { transition: 'none' },
            [`& .${outlinedInputClasses.notchedOutline}`]: {
              // Labels sit above the control even when a select forces a notch.
              top: 0,
              '& legend': { display: 'none' },
              borderWidth: '1px',
              borderColor: `color-mix(in srgb, ${color.borderStrong} 55%, ${color.status.neutral})`,
              transition: theme.transitions.create(['border-color'], {
                duration: motion.stateChange.duration,
                easing: motion.stateChange.timingFunction,
              }),
            },
            [`&:hover:not(.${outlinedInputClasses.disabled}, .${outlinedInputClasses.focused}, .${outlinedInputClasses.error}) .${outlinedInputClasses.notchedOutline}`]:
              {
                borderColor: color.onSurface,
              },
            [`&.${outlinedInputClasses.focused}`]: {
              boxShadow: `0 0 0 2px color-mix(in srgb, ${color.focus} 14%, transparent)`,
              [`& .${outlinedInputClasses.notchedOutline}`]: {
                borderWidth: '1px',
                borderColor: mode === 'light' ? color.accentBorder : color.accent,
              },
            },
            [`&.${outlinedInputClasses.error}, &:has(:user-invalid), &:has([aria-invalid="true"])`]: {
              [`& .${outlinedInputClasses.notchedOutline}`]: {
                borderWidth: '1px',
                borderColor: color.status.negative,
              },
              [`&.${outlinedInputClasses.focused}`]: {
                boxShadow: `0 0 0 2px color-mix(in srgb, ${color.status.negative} 20%, transparent)`,
              },
            },
            [`&.${outlinedInputClasses.disabled}`]: {
              backgroundColor: color.surfaceSubtle,
              color: color.textSecondary,
              [`& .${outlinedInputClasses.notchedOutline}`]: {
                borderColor: color.border,
              },
              '& .MuiInputBase-input, & .MuiSelect-select': {
                WebkitTextFillColor: color.textSecondary,
                color: color.textSecondary,
                opacity: 1,
              },
            },
            [`&:has(> input[readonly])`]: {
              backgroundColor: color.surfaceSubtle,
            },
            [`&:has(.wb-unit-slot)`]: {
              paddingRight: 0,
            },
            [`&:has(.wb-prefix-slot)`]: {
              paddingLeft: 0,
            },
            [`&.${outlinedInputClasses.adornedStart}:not(:has(.wb-prefix-slot))`]: {
              paddingLeft: spacing.sm,
            },
            [`&.${outlinedInputClasses.adornedEnd}:not(:has(.wb-unit-slot))`]: {
              paddingRight: spacing.sm,
            },
          }),
          input: {
            color: color.onSurface,
            '&::placeholder': {
              color: color.textSecondary,
              opacity: 0.72,
            },
            '&.Mui-disabled': {
              WebkitTextFillColor: color.textSecondary,
              color: color.textSecondary,
            },
          },
          sizeSmall: {
            ...inputTypography,
            '& > select.MuiNativeSelect-select': {
              boxSizing: 'border-box',
              height: sizes.control,
              paddingBlock: 0,
              paddingInlineStart: spacing.sm,
            },
            [`& > input.${outlinedInputClasses.input}`]: {
              boxSizing: 'border-box',
              height: sizes.control,
              paddingBlock: 0,
              paddingInline: `${spacing.sm}px`,
            },
            '&.MuiInputBase-multiline': {
              paddingBlock: `calc((${sizes.control}px - ${inputTypography.lineHeight}) / 2)`,
              paddingInline: `${spacing.sm}px`,
            },
          },
        },
      },
      MuiInputAdornment: {
        styleOverrides: {
          root: {
            color: color.textSecondary,
            marginLeft: 0,
            marginRight: 0,
            maxHeight: 'none',
          },
        },
      },
      MuiSelect: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          select: {
            ...inputTypography,
            boxSizing: 'border-box',
            display: 'flex',
            alignItems: 'center',
            minHeight: `${sizes.control}px !important`,
            height: `${sizes.control}px`,
            paddingTop: 0,
            paddingBottom: 0,
            paddingLeft: `${spacing.sm}px`,
            paddingRight: '28px !important',
            '&.Mui-disabled': {
              WebkitTextFillColor: color.textSecondary,
              color: color.textSecondary,
            },
          },
          icon: {
            color: color.textSecondary,
            right: 6,
            '&.Mui-disabled': {
              color: color.textSecondary,
              opacity: 0.65,
            },
          },
        },
      },
      MuiToggleButtonGroup: {
        styleOverrides: {
          root: {
            borderRadius: radii.sm,
            backgroundColor: color.surface,
          },
          grouped: {
            '&:not(:first-of-type)': {
              borderLeftColor: color.border,
              marginLeft: -1,
            },
            '&.Mui-selected': {
              borderColor: color.accentBorder,
              borderLeftColor: color.accentBorder,
              zIndex: 1,
            },
            '&.Mui-disabled.Mui-selected': {
              borderColor: `color-mix(in srgb, ${color.accentBorder} 70%, ${color.border})`,
              borderLeftColor: `color-mix(in srgb, ${color.accentBorder} 70%, ${color.border})`,
              zIndex: 1,
            },
          },
        },
      },
      MuiToggleButton: {
        styleOverrides: {
          root: {
            ...typography.labelSm,
            textTransform: 'none',
            minHeight: sizes.control,
            height: sizes.control,
            paddingBlock: 0,
            paddingInline: spacing.sm,
            borderColor: color.borderStrong,
            color: color.textSecondary,
            backgroundColor: color.surface,
            borderRadius: radii.sm,
            transition: `background-color ${motion.stateChange.duration}ms ease-out, border-color ${motion.stateChange.duration}ms ease-out, color ${motion.stateChange.duration}ms ease-out`,
            '@media (prefers-reduced-motion: reduce)': { transition: 'none' },
            '&:hover': {
              backgroundColor: color.surfaceSubtle,
              color: color.onSurface,
            },
            '&.Mui-selected': {
              backgroundColor: color.accentSurface,
              color: mode === 'light' ? `color-mix(in srgb, ${color.accent} 78%, ${color.surface})` : color.accent,
              borderColor: color.accentBorder,
              fontWeight: 500,
              zIndex: 1,
              '&:hover': {
                backgroundColor: color.accentSurface,
              },
            },
            '&.Mui-disabled': {
              color: color.textSecondary,
              borderColor: color.border,
              backgroundColor: color.surfaceSubtle,
              '&.Mui-selected': {
                backgroundColor: color.accentSurface,
                color: mode === 'light' ? `color-mix(in srgb, ${color.accent} 65%, ${color.textSecondary})` : color.accent,
                borderColor: `color-mix(in srgb, ${color.accentBorder} 70%, ${color.border})`,
                opacity: 0.85,
              },
            },
          },
        },
      },
      MuiFormControlLabel: {
        styleOverrides: {
          root: {
            marginLeft: 0,
            marginRight: 0,
            gap: 6,
            alignItems: 'center',
          },
          label: {
            ...inputTypography,
            color: color.onSurface,
            userSelect: 'none',
            '&.Mui-disabled': {
              color: color.textSecondary,
            },
          },
        },
      },
      MuiCheckbox: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          root: {
            padding: 3,
            color: color.borderStrong,
            '&.Mui-disabled': { color: color.border },
          },
        },
      },
      MuiRadio: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          root: {
            padding: 3,
            color: color.borderStrong,
            '&.Mui-disabled': { color: color.border },
          },
        },
      },
      MuiSwitch: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          root: { padding: 6 },
          track: { backgroundColor: color.borderStrong, opacity: 0.65 },
        },
      },
      MuiSlider: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          root: { paddingBlock: 8 },
          rail: { backgroundColor: color.borderStrong, opacity: 0.45 },
          thumb: {
            width: 14,
            height: 14,
            boxShadow: 'none',
            border: `2px solid ${color.surface}`,
            '&:hover, &.Mui-focusVisible': {
              boxShadow: `0 0 0 4px color-mix(in srgb, ${color.focus} 20%, transparent)`,
            },
          },
        },
      },
      MuiChip: {
        defaultProps: { size: 'small' },
        styleOverrides: {
          root: {
            ...typography.labelSm,
            height: 22,
            borderRadius: radii.sm,
          },
        },
      },
      MuiTab: {
        styleOverrides: {
          root: {
            ...typography.labelSm,
            textTransform: 'none',
            borderRadius: radii.none,
            minHeight: spacing.shell.muiTabMin,
          },
        },
      },
      MuiTabs: { styleOverrides: { root: { minHeight: spacing.shell.muiTabMin } } },
      MuiPaper: {
        defaultProps: { elevation: 0 },
        styleOverrides: { root: { backgroundImage: 'none', borderRadius: radii.panel } },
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
      MuiTableCell: {
        styleOverrides: {
          head: {
            ...typography.labelSm,
            backgroundColor: color.canvas,
            color: color.onSurface,
            borderBottomColor: color.border,
          },
          body: {
            ...typography.tableCell,
            borderBottomColor: color.border,
          },
        },
      },
      MuiAlert: {
        styleOverrides: {
          root: {
            borderRadius: radii.panel,
            ...typography.bodySm,
          },
        },
      },
      MuiTooltip: {
        defaultProps: { arrow: true, enterDelay: 300 },
      },
    },
  }, MUI_LOCALES[locale] ?? enUS);
}
