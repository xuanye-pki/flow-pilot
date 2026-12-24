import { useMemo } from 'react';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';
import { Alert, Box, Paper, Stack, Typography, useTheme } from '@mui/material';
import { i18n } from '../../shared/i18n';
import { SpectrumChart } from '../../shared/adapters/charts/SpectrumChart';
import { colors, spacing, typography } from '../../shared/tokens/designTokens';
import type { MethodScanPreview } from './methodApi';

export interface ScanSpectrumPreviewProps {
  preview: MethodScanPreview | null;
  measurementMode: string;
  slitBandwidthNm: number;
  intervalInput: string;
  startWavelengthInput: string;
  endWavelengthInput: string;
  uvLampEnabled: boolean;
  visibleLampEnabled: boolean;
  multiple: boolean;
}

function resolveOrdinateLabel(mode: string): string {
  switch (mode) {
    case 'Absorbance':
      return i18n.t('common:chart.ordinateAxis.Absorbance');
    case 'PercentTransmittance':
      return i18n.t('common:chart.ordinateAxis.Transmittance');
    case 'PercentReflectance':
      return i18n.t('common:chart.ordinateAxis.Reflectance');
    case 'E1':
      return i18n.t('common:chart.ordinateAxis.E1');
    case 'E2':
      return i18n.t('common:chart.ordinateAxis.E2');
    default:
      return mode;
  }
}

function convertSyntheticOrdinate(absY: number, mode: string): number {
  if (mode === 'PercentTransmittance' || mode === 'PercentReflectance') {
    return 100 * Math.pow(10, -Math.max(-2, Math.min(5, absY)));
  }
  return absY;
}

/**
 * Generates an illustrative synthetic curve across `[minWl, maxWl]` for acquisition range preview only.
 * Never represents measured instrument data or processing output.
 */
function buildSyntheticAcquisitionSeries(
  minWl: number,
  maxWl: number,
  measurementMode: string,
): Array<[number, number]> {
  if (!(maxWl > minWl)) return [];
  const count = 140;
  const points: Array<[number, number]> = [];
  for (let i = 0; i <= count; i++) {
    const t = i / count;
    const x = minWl + (maxWl - minWl) * t;
    const p1 = 0.86 * Math.exp(-Math.pow((t - 0.3) / 0.065, 2));
    const p2 = 0.46 * Math.exp(-Math.pow((t - 0.44) / 0.075, 2));
    const p3 = 0.24 * Math.exp(-Math.pow((t - 0.68) / 0.05, 2));
    const noise = 0.026 * Math.sin(i * 1.85) + 0.014 * Math.cos(i * 3.6);
    const absY = Math.max(0.02, 0.06 + p1 + p2 + p3 + noise);
    const y = convertSyntheticOrdinate(absY, measurementMode);
    points.push([Number(x.toFixed(4)), Number(y.toFixed(5))]);
  }
  return points;
}

export interface BuildScanChartOptionInput {
  startWavelengthNm: number;
  endWavelengthNm: number;
  measurementMode: string;
  uvLampEnabled: boolean;
  visibleLampEnabled: boolean;
  lampSwitchWavelengthNm: number | null;
  themeMode: 'light' | 'dark';
}

/**
 * Builds the ECharts option for Scan acquisition range preview, matching spectrum-uv's
 * `buildSpectrumChartOption` visual style (colors, dashed amber lamp switch line, axes, grid).
 */
export function buildScanChartOption({
  startWavelengthNm,
  endWavelengthNm,
  measurementMode,
  uvLampEnabled,
  visibleLampEnabled,
  lampSwitchWavelengthNm,
  themeMode,
}: BuildScanChartOptionInput): EChartsOption {
  const minWl = Math.min(startWavelengthNm, endWavelengthNm);
  const maxWl = Math.max(startWavelengthNm, endWavelengthNm);
  if (!Number.isFinite(minWl) || !Number.isFinite(maxWl) || !(maxWl > minWl)) {
    return { animation: false, series: [] };
  }

  const palette = colors[themeMode];
  const isDark = themeMode === 'dark';
  const primaryCurve = isDark ? colors.series.tealDark : colors.series.teal;
  const changeoverColor = isDark ? colors.series.amberDark : colors.series.amber;

  const axisText = {
    color: palette.textSecondary,
    fontFamily: typography.chartLabel.fontFamily,
    fontSize: typography.chartLabel.fontSize,
  };
  const axisLine = { lineStyle: { color: palette.borderStrong } };
  const splitLine = { lineStyle: { color: palette.border, width: spacing.chart.gridLine } };

  const points = buildSyntheticAcquisitionSeries(minWl, maxWl, measurementMode);
  const markLineData: Array<Record<string, unknown>> = [];
  if (
    uvLampEnabled &&
    visibleLampEnabled &&
    lampSwitchWavelengthNm !== null &&
    Number.isFinite(lampSwitchWavelengthNm) &&
    lampSwitchWavelengthNm >= minWl &&
    lampSwitchWavelengthNm <= maxWl
  ) {
    markLineData.push({
      xAxis: lampSwitchWavelengthNm,
      lineStyle: { color: changeoverColor, type: 'dashed', width: spacing.chart.line },
      label: {
        position: 'insideEndTop',
        distance: 4,
        formatter: i18n.t('common:chart.switchLabel', { wavelength: lampSwitchWavelengthNm }),
        color: changeoverColor,
        fontSize: 11,
      },
    });
  }

  return {
    animation: false,
    backgroundColor: 'transparent',
    tooltip: {
      trigger: 'axis',
      confine: true,
      backgroundColor: palette.surface,
      borderColor: palette.borderStrong,
      textStyle: {
        color: palette.onSurface,
        fontFamily: typography.chartLabel.fontFamily,
        fontSize: typography.chartLabel.fontSize,
      },
      valueFormatter: (val) => (typeof val === 'number' ? val.toFixed(4) : String(val ?? '—')),
    },
    legend: {
      type: 'scroll',
      top: 0,
      left: 0,
      itemWidth: 14,
      itemHeight: 8,
      itemGap: 10,
      pageIconSize: 10,
      textStyle: {
        fontSize: 11,
        fontFamily: typography.chartLabel.fontFamily,
        color: palette.textSecondary,
      },
    },
    grid: {
      left: 62,
      right: 16,
      top: 38,
      bottom: 40,
    },
    xAxis: {
      type: 'value',
      name: i18n.t('common:chart.wavelengthNm'),
      nameLocation: 'middle',
      nameGap: 24,
      nameTextStyle: axisText,
      min: minWl,
      max: maxWl,
      axisLabel: axisText,
      axisLine,
      splitLine,
    },
    yAxis: {
      type: 'value',
      scale: true,
      name: resolveOrdinateLabel(measurementMode),
      nameLocation: 'middle',
      nameGap: 46,
      nameRotate: 90,
      nameTextStyle: axisText,
      axisLabel: axisText,
      axisLine: { ...axisLine, show: true },
      splitLine,
    },
    series: [
      {
        name: i18n.t('common:chart.referenceSpectrum'),
        type: 'line',
        data: points,
        showSymbol: false,
        lineStyle: { width: spacing.chart.selectedLine, color: primaryCurve },
        itemStyle: { color: primaryCurve },
        markLine: markLineData.length > 0 ? { symbol: 'none', silent: true, data: markLineData as never } : undefined,
      },
    ],
  };
}

export function ScanSpectrumPreview({
  preview,
  measurementMode,
  slitBandwidthNm,
  intervalInput,
  startWavelengthInput,
  endWavelengthInput,
  uvLampEnabled,
  visibleLampEnabled,
  multiple,
}: ScanSpectrumPreviewProps) {
  const { t } = useTranslation('methods');
  const theme = useTheme();
  const themeMode = theme.palette.mode === 'dark' ? 'dark' : 'light';

  const chartOption = useMemo(() => {
    if (!preview) return null;
    return buildScanChartOption({
      startWavelengthNm: preview.startWavelengthNm,
      endWavelengthNm: preview.endWavelengthNm,
      measurementMode,
      uvLampEnabled,
      visibleLampEnabled,
      lampSwitchWavelengthNm: preview.lampSwitchWavelengthNm ?? null,
      themeMode,
    });
  }, [preview, measurementMode, uvLampEnabled, visibleLampEnabled, themeMode]);

  const rangeText = preview
    ? `${preview.startWavelengthNm} – ${preview.endWavelengthNm} nm`
    : `${startWavelengthInput} – ${endWavelengthInput} nm`;

  return (
    <Stack component="section" aria-label={t('rightDock.spectrum.scanRangeLampSwitch')} spacing={1.5}>
      {chartOption ? (
        <>
          <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
            <Typography variant="h3" sx={{ textWrap: 'balance' }}>
              {t('rightDock.spectrum.scanRangeLampSwitch')}
            </Typography>
            <Box component="span" className="wb-pill" sx={{ borderColor: 'transparent' }}>
              {t('rightDock.spectrum.syntheticPreview')}
            </Box>
          </Stack>
          <Paper variant="outlined" sx={{ p: 1, borderColor: 'var(--wb-rule)', bgcolor: 'var(--wb-surface)' }}>
            <SpectrumChart
              option={chartOption}
              height="clamp(280px, 34dvh, 320px)"
              ariaLabel={t('scanCycle.svgAria')}
            />
          </Paper>
        </>
      ) : (
        <Alert severity="warning">{t('rightDock.spectrum.previewPausedAcq')}</Alert>
      )}

      <Box component="dl" className="tabular-nums" sx={{ m: 0, pt: 1.5, borderTop: '1px solid var(--wb-rule)' }}>
        <Stack spacing={0.75}>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">
              {t('rightDock.spectrum.wavelengthRange')}
            </Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
              {rangeText}
            </Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">
              {t('rightDock.spectrum.ordinate')}
            </Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
              {measurementMode}
            </Typography>
          </Stack>
          <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
            <Typography component="dt" variant="body2" color="text.secondary">
              {t('rightDock.spectrum.slitInterval')}
            </Typography>
            <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
              {slitBandwidthNm} nm / {intervalInput} nm
            </Typography>
          </Stack>
          {preview && (
            <>
              <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                <Typography component="dt" variant="body2" color="text.secondary">
                  {t('dataCollection.estPoints')}
                </Typography>
                <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                  {preview.pointsPerScan}
                </Typography>
              </Stack>
              <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                <Typography component="dt" variant="body2" color="text.secondary">
                  {multiple ? t('dataCollection.perScan') : t('dataCollection.estScanTime')}
                </Typography>
                <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                  {preview.scanSeconds.toFixed(1)} s
                </Typography>
              </Stack>
              {multiple && (
                <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 1 }}>
                  <Typography component="dt" variant="body2" color="text.secondary">
                    {t('dataCollection.estTotal')}
                  </Typography>
                  <Typography component="dd" variant="body2" sx={{ m: 0, fontWeight: 600 }}>
                    {preview.totalSeconds == null
                      ? '—'
                      : `${preview.totalIsLowerBound ? '≥ ' : ''}${preview.totalSeconds.toFixed(1)} s`}
                  </Typography>
                </Stack>
              )}
            </>
          )}
        </Stack>
      </Box>
    </Stack>
  );
}
