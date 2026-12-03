import { useMemo } from 'react';
import { useTheme } from '@mui/material/styles';
import { themeQuartz } from 'ag-grid-community';

export function useWorkbenchGrid(dense: boolean) {
  const { palette, typography } = useTheme();
  return useMemo(() => themeQuartz.withParams({
    accentColor: palette.primary.main, backgroundColor: palette.background.paper,
    foregroundColor: palette.text.primary, borderColor: palette.divider, headerBackgroundColor: palette.background.paper,
    fontFamily: typography.fontFamily, fontSize: 13, headerHeight: dense ? 26 : 30, rowHeight: dense ? 24 : 28,
    wrapperBorderRadius: 6,
  }), [dense, palette, typography.fontFamily]);
}
