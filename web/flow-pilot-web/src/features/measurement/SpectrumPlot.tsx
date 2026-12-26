import { useEffect, useMemo, useRef } from 'react';
import { useTheme } from '@mui/material/styles';
import { LineChart } from 'echarts/charts';
import { DataZoomComponent, GridComponent, MarkPointComponent, TooltipComponent } from 'echarts/components';
import { init, use as registerECharts, type EChartsType } from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import { useTranslation } from 'react-i18next';
import { i18n } from '../../shared/i18n';
import { colors, spacing, typography } from '../../shared/tokens/designTokens';
import type { SpectrumPoint } from './acquisitionTypes';

registerECharts([LineChart, DataZoomComponent, GridComponent, MarkPointComponent, TooltipComponent, CanvasRenderer]);

// The dark Measurement Workspace prototype uses this teal for the same series.
const spectrumColors = { light: colors.series.teal, dark: '#2CA6AA' };

export function spectrumDisplaySeries(points: readonly SpectrumPoint[], stepNm?: number) {
  const series: [number, number | null][] = [];
  let previous: SpectrumPoint | undefined;
  for (const point of points) {
    if (!Number.isFinite(point.wavelengthNm)) continue;
    // A skipped wavelength is a display gap. The source spectrum remains unchanged.
    if (previous && stepNm && Math.abs(previous.wavelengthNm - point.wavelengthNm) > stepNm * 1.5) {
      series.push([(previous.wavelengthNm + point.wavelengthNm) / 2, null]);
    }
    series.push([point.wavelengthNm, point.signalValue !== null && Number.isFinite(point.signalValue)
      ? point.signalValue : null]);
    previous = point;
  }
  return series;
}

export function formatSpectrumYAxisLabel(yUnit?: string): string {
  if (yUnit === '%T') return i18n.t('measurement:plot.yAxisTransmittance');
  if (yUnit === 'A') return i18n.t('measurement:plot.yAxisAbsorbance');
  return yUnit ? i18n.t('measurement:plot.yAxisSignalWithUnit', { unit: yUnit }) : i18n.t('measurement:plot.yAxisSignal');
}

function formatSpectrumQuantityName(yUnit?: string): string {
  if (yUnit === '%T') return i18n.t('measurement:plot.quantityTransmittance');
  if (yUnit === 'A') return i18n.t('measurement:plot.quantityAbsorbance');
  return i18n.t('measurement:plot.quantitySignal');
}

export function formatSpectrumTooltip(params: unknown, xUnit: string, yUnit: string): string {
  const first = Array.isArray(params) ? params[0] : params;
  if (!first || typeof first !== 'object' || !('value' in first)) {
    return '';
  }
  const value = (first as { value?: unknown }).value;
  if (!Array.isArray(value) || value.length < 2) {
    return '';
  }
  const [rawX, rawY] = value;
  const xText = typeof rawX === 'number' && Number.isFinite(rawX) ? `${rawX} ${xUnit}` : '—';
  const quantity = formatSpectrumQuantityName(yUnit);
  const yText = typeof rawY === 'number' && Number.isFinite(rawY)
    ? (yUnit ? `${rawY} ${yUnit}` : String(rawY))
    : '—';
  return `${xText}<br/>${quantity}: ${yText}`;
}

export interface SpectrumPlotColors {
  textSecondary: string;
  borderStrong: string;
  border: string;
  surface: string;
  onSurface: string;
  accentSurface: string;
}

export interface SpectrumPlotOptionInput {
  color: SpectrumPlotColors;
  dataColor: string;
  series: [number, number | null][];
  xUnit: string;
  yUnit: string;
  zoomStart: number;
  zoomEnd: number;
  highlight?: { x: number; y: number };
}

export function buildSpectrumPlotOption({
  color,
  dataColor,
  series,
  xUnit,
  yUnit,
  zoomStart,
  zoomEnd,
  highlight,
}: SpectrumPlotOptionInput) {
  const axisText = { color: color.textSecondary, fontFamily: typography.chartLabel.fontFamily, fontSize: typography.chartLabel.fontSize };
  const axisLine = { lineStyle: { color: color.borderStrong } };
  const splitLine = { lineStyle: { color: color.border, width: spacing.chart.gridLine } };

  return {
    animation: false,
    grid: { left: 62, right: 24, top: 28, bottom: 67 },
    tooltip: {
      trigger: 'axis' as const,
      axisPointer: { type: 'line' as const },
      confine: true,
      backgroundColor: color.surface,
      borderColor: color.borderStrong,
      textStyle: { color: color.onSurface },
      formatter: (params: unknown) => formatSpectrumTooltip(params, xUnit, yUnit),
    },
    xAxis: {
      type: 'value' as const,
      name: xUnit === 'cm⁻¹'
        ? i18n.t('measurement:plot.xAxisWavenumber', { unit: xUnit })
        : i18n.t('measurement:plot.xAxisWavelength', { unit: xUnit }),
      nameLocation: 'middle' as const,
      nameGap: 29,
      nameTextStyle: axisText,
      axisLabel: axisText,
      axisLine,
      splitLine,
      min: series.length ? ('dataMin' as const) : 380,
      max: series.length ? ('dataMax' as const) : 780,
    },
    yAxis: {
      type: 'value' as const,
      name: formatSpectrumYAxisLabel(yUnit),
      nameTextStyle: axisText,
      axisLabel: axisText,
      axisLine: { ...axisLine, show: true },
      splitLine,
    },
    dataZoom: [
      { type: 'inside' as const, start: zoomStart, end: zoomEnd, filterMode: 'none' as const },
      {
        type: 'slider' as const,
        start: zoomStart,
        end: zoomEnd,
        filterMode: 'none' as const,
        height: 15,
        bottom: 5,
        showDetail: false,
        brushSelect: false,
        borderColor: color.border,
        fillerColor: color.accentSurface,
      },
    ],
    series: [{
      type: 'line' as const,
      data: series,
      connectNulls: false,
      showSymbol: series.length === 1,
      symbolSize: spacing.chart.marker,
      lineStyle: { width: spacing.chart.selectedLine, color: dataColor },
      itemStyle: { color: dataColor },
      markPoint: { symbol: 'circle', symbolSize: 12, label: { show: false },
        data: highlight ? [{ coord: [highlight.x, highlight.y] }] : [] },
    }],
  };
}

export interface SpectrumViewport { start: number; end: number }

interface SpectrumPlotProps {
  points: readonly SpectrumPoint[];
  xUnit?: string;
  yUnit?: string;
  stepNm?: number;
  viewport?: SpectrumViewport;
  onViewportChange?: (viewport: SpectrumViewport) => void;
  highlight?: { x: number; y: number };
}

export function SpectrumPlot({ points, xUnit = 'nm', yUnit = 'A', stepNm, viewport, onViewportChange, highlight }: SpectrumPlotProps) {
  const { t } = useTranslation('measurement');
  const theme = useTheme();
  const canvas = useRef<HTMLDivElement>(null);
  const chart = useRef<EChartsType | null>(null);
  const listener = useRef(onViewportChange);
  const series = useMemo(() => spectrumDisplaySeries(points, stepNm), [points, stepNm]);

  useEffect(() => {
    listener.current = onViewportChange;
  }, [onViewportChange]);

  useEffect(() => {
    const host = canvas.current;
    if (!host?.clientWidth || !host.clientHeight || typeof ResizeObserver === 'undefined') return;
    const plot = init(host);
    chart.current = plot;
    const resize = new ResizeObserver(() => plot.resize());
    resize.observe(host);
    plot.on('datazoom', (payload) => {
      if (!payload || typeof payload !== 'object') return;
      const event = payload as { start?: number; end?: number; batch?: SpectrumViewport[] };
      const range = event.batch?.[0] ?? event;
      if (typeof range.start === 'number' && typeof range.end === 'number') {
        listener.current?.({ start: range.start, end: range.end });
      }
    });
    return () => {
      resize.disconnect();
      chart.current = null;
      plot.dispose();
    };
  }, []);

  const color = colors[theme.palette.mode];
  const dataColor = spectrumColors[theme.palette.mode];
  const zoomStart = viewport?.start ?? 0;
  const zoomEnd = viewport?.end ?? 100;
  const yAxisLabel = formatSpectrumYAxisLabel(yUnit);

  useEffect(() => {
    chart.current?.setOption(buildSpectrumPlotOption({
      color,
      dataColor,
      series,
      xUnit,
      yUnit,
      zoomStart,
      zoomEnd,
      highlight,
    }));
  }, [color, dataColor, series, xUnit, yUnit, zoomStart, zoomEnd, highlight]);

  return (
    <div className="wb-plot-frame">
      <div
        ref={canvas}
        className="wb-plot"
        aria-label={t('plot.ariaLabel', { count: points.length })}
        aria-description={highlight
          ? t('plot.ariaDescriptionHighlight', { label: yAxisLabel })
          : t('plot.ariaDescription', { label: yAxisLabel })}
        data-x-unit={xUnit}
        data-y-unit={yUnit}
        role="img"
      />
      {points.length === 0 && <p className="wb-plot-empty">{t('plot.empty')}</p>}
    </div>
  );
}
