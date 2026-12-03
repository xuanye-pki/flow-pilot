import { useEffect, useMemo, useRef } from 'react';
import { useTheme } from '@mui/material/styles';
import { LineChart } from 'echarts/charts';
import { DataZoomComponent, GridComponent, TooltipComponent } from 'echarts/components';
import { init, use, type EChartsType } from 'echarts/core';
import { CanvasRenderer } from 'echarts/renderers';
import type { SpectrumPoint } from './acquisitionTypes';

use([LineChart, DataZoomComponent, GridComponent, TooltipComponent, CanvasRenderer]);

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

export interface SpectrumViewport { start: number; end: number }

interface SpectrumPlotProps {
  points: readonly SpectrumPoint[];
  xUnit?: string;
  yUnit?: string;
  stepNm?: number;
  viewport?: SpectrumViewport;
  onViewportChange?: (viewport: SpectrumViewport) => void;
}

export function SpectrumPlot({ points, xUnit = 'nm', yUnit = 'A', stepNm, viewport, onViewportChange }: SpectrumPlotProps) {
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

  const ink = theme.palette.text.secondary;
  const rule = theme.palette.divider;
  const dataColor = theme.palette.mode === 'dark' ? '#67cbcf' : '#007d84';
  const zoomStart = viewport?.start ?? 0;
  const zoomEnd = viewport?.end ?? 100;

  useEffect(() => {
    chart.current?.setOption({
      animation: false,
      grid: { left: 62, right: 28, top: 34, bottom: 67 },
      tooltip: { trigger: 'axis', axisPointer: { type: 'line' }, confine: true },
      xAxis: {
        type: 'value', name: `波长 (${xUnit})`, nameLocation: 'middle', nameGap: 29,
        nameTextStyle: { color: ink }, axisLabel: { color: ink }, axisLine: { lineStyle: { color: rule } },
        splitLine: { show: false }, min: series.length ? 'dataMin' : 380, max: series.length ? 'dataMax' : 780,
      },
      yAxis: {
        type: 'value', name: `信号 (${yUnit})`, nameTextStyle: { color: ink },
        axisLabel: { color: ink }, splitLine: { lineStyle: { color: rule, type: 'dashed' } },
      },
      dataZoom: [
        { type: 'inside', start: zoomStart, end: zoomEnd, filterMode: 'none' },
        { type: 'slider', start: zoomStart, end: zoomEnd, filterMode: 'none', height: 15, bottom: 5,
          showDetail: false, brushSelect: false, borderColor: rule, fillerColor: '#00858e22' },
      ],
      series: [{ type: 'line', data: series, connectNulls: false, showSymbol: series.length === 1,
        lineStyle: { width: 1.8, color: dataColor }, itemStyle: { color: dataColor } }],
    });
  }, [dataColor, ink, rule, series, xUnit, yUnit, zoomStart, zoomEnd]);

  return (
    <div className="wb-plot-frame">
      <div ref={canvas} className="wb-plot" aria-label={`光谱图，${points.length} 个数据点`} role="img" />
      {points.length === 0 && <p className="wb-plot-empty">暂无光谱数据</p>}
    </div>
  );
}
