import { nativeSelectClasses } from '@mui/material/NativeSelect';
import { outlinedInputClasses } from '@mui/material/OutlinedInput';
import type { Theme } from '@mui/material/styles';
import { colors, spacing } from '../../tokens/designTokens';

declare module '@mui/material/styles' {
  interface Theme {
    formDensity?: keyof typeof spacing.density;
  }

  interface ThemeOptions {
    formDensity?: keyof typeof spacing.density;
  }
}

export function formSizes(theme: Theme) {
  return spacing.density[theme.formDensity ?? 'standard'];
}

export function formControlSx(theme: Theme) {
  const controlSize = {
    boxSizing: 'border-box',
    height: 'auto',
    minHeight: formSizes(theme).control,
    paddingBlock: 0,
  };
  return {
    [`& input.${outlinedInputClasses.input}`]: { ...controlSize, paddingInline: `${spacing.sm}px` },
    [`& select.${nativeSelectClasses.select}`]: { ...controlSize, paddingInlineStart: `${spacing.sm}px` },
    [`&:has(> input[readonly]), & .${outlinedInputClasses.root}:has(> input[readonly])`]: {
      backgroundColor: colors[theme.palette.mode].surfaceSubtle,
    },
  };
}
