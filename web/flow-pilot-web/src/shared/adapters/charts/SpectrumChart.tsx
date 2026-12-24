import { useEffect, useRef } from 'react';
import * as echarts from 'echarts';
import type { EChartsOption } from 'echarts';
import { Box } from '@mui/material';

export interface SpectrumChartClickParams {
  seriesId?: string;
  seriesName?: string;
  seriesType?: string;
  dataIndex?: number;
  data?: unknown;
  name?: string;
}

export interface SpectrumChartProps {
  option: EChartsOption;
  height?: number | string;
  ariaLabel?: string;
  onChartClick?: (params: SpectrumChartClickParams) => void;
}

function hasCanvasSupport(): boolean {
  if (typeof document === 'undefined') return false;
  try {
    const canvas = document.createElement('canvas');
    return typeof canvas.getContext === 'function' && canvas.getContext('2d') !== null;
  } catch {
    return false;
  }
}

export function SpectrumChart({ option, height = 220, ariaLabel, onChartClick }: SpectrumChartProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const chartRef = useRef<echarts.ECharts | null>(null);
  const onClickRef = useRef<SpectrumChartProps['onChartClick']>(onChartClick);
  onClickRef.current = onChartClick;

  useEffect(() => {
    const el = containerRef.current;
    if (!el || !hasCanvasSupport()) return;

    const instance = echarts.init(el);
    chartRef.current = instance;
    instance.setOption(option, { notMerge: true });

    instance.on('click', (params: unknown) => {
      const p = params as SpectrumChartClickParams;
      onClickRef.current?.({
        seriesId: p.seriesId,
        seriesName: p.seriesName,
        seriesType: p.seriesType,
        dataIndex: p.dataIndex,
        data: p.data,
        name: p.name,
      });
    });

    const observer = typeof ResizeObserver === 'function'
      ? new ResizeObserver(() => {
          instance.resize();
        })
      : null;
    observer?.observe(el);

    return () => {
      observer?.disconnect();
      instance.dispose();
      chartRef.current = null;
    };
    // Initial option is applied on mount; subsequent updates run in the effect below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!chartRef.current) return;
    chartRef.current.setOption(option, { notMerge: true });
  }, [option]);

  return (
    <Box
      ref={containerRef}
      role={ariaLabel ? 'img' : undefined}
      aria-label={ariaLabel}
      sx={{
        width: '100%',
        height,
        minHeight: typeof height === 'number' ? height : 180,
      }}
    />
  );
}
