import { useMemo } from 'react';
import { useTheme } from '@mui/material/styles';
import { themeQuartz } from 'ag-grid-community';
import { colors, radii, spacing, typography } from '../../shared/tokens/designTokens';

export function useWorkbenchGrid(dense: boolean) {
  const { palette } = useTheme();
  const density = spacing.density[dense ? 'compact' : 'standard'];
  const color = colors[palette.mode];
  return useMemo(() => themeQuartz.withParams({
    accentColor: palette.primary.main, backgroundColor: palette.background.paper,
    foregroundColor: palette.text.primary, borderColor: palette.divider, headerBackgroundColor: color.canvas,
    selectedRowBackgroundColor: color.accentSurface,
    fontFamily: typography.tableCell.fontFamily, fontSize: typography.tableCell.fontSize,
    headerFontWeight: typography.labelSm.fontWeight, headerHeight: density.gridHeader, rowHeight: density.gridRow,
    wrapperBorderRadius: radii.none,
  }), [color, density, palette]);
}
