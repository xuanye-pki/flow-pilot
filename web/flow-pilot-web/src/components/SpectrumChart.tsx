import type { SpectrumPoint } from '../types/api';

export interface SpectrumChartProps {
  points: readonly SpectrumPoint[];
  xUnit: string;
  yUnit: string;
  isLivePreview: boolean;
  isPartial: boolean;
}

const VIEW_WIDTH = 720;
const VIEW_HEIGHT = 300;
const PAD_LEFT = 64;
const PAD_RIGHT = 20;
const PAD_TOP = 20;
const PAD_BOTTOM = 44;

export function SpectrumChart({
  points,
  xUnit,
  yUnit,
  isLivePreview,
  isPartial,
}: SpectrumChartProps) {
  if (points.length === 0) {
    return (
      <div className="spectrum-empty" data-testid="spectrum-chart-empty">
        <p>No discrete spectrum points available yet.</p>
      </div>
    );
  }

  let minX = points[0].wavelengthNm;
  let maxX = points[0].wavelengthNm;
  let minY = Number.POSITIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  let finiteSignalCount = 0;

  for (const pt of points) {
    if (pt.wavelengthNm < minX) minX = pt.wavelengthNm;
    if (pt.wavelengthNm > maxX) maxX = pt.wavelengthNm;
    if (pt.signalValue !== null && Number.isFinite(pt.signalValue)) {
      finiteSignalCount += 1;
      if (pt.signalValue < minY) minY = pt.signalValue;
      if (pt.signalValue > maxY) maxY = pt.signalValue;
    }
  }

  if (finiteSignalCount === 0) {
    minY = 0;
    maxY = 1;
  }

  const invalidSignalCount = points.length - finiteSignalCount;

  const plotWidth = VIEW_WIDTH - PAD_LEFT - PAD_RIGHT;
  const plotHeight = VIEW_HEIGHT - PAD_TOP - PAD_BOTTOM;

  const spanX = maxX - minX;
  const spanY = maxY - minY;

  const projectX = (wl: number): number =>
    spanX === 0 ? PAD_LEFT + plotWidth / 2 : PAD_LEFT + ((wl - minX) / spanX) * plotWidth;

  const projectY = (val: number): number =>
    spanY === 0 ? PAD_TOP + plotHeight / 2 : PAD_TOP + (1 - (val - minY) / spanY) * plotHeight;

  interface ProjectedFinitePoint {
    pt: SpectrumChartProps['points'][number] & { signalValue: number };
    x: number;
    y: number;
    idx: number;
  }

  const segments: ProjectedFinitePoint[][] = [];
  const finitePoints: ProjectedFinitePoint[] = [];
  let currentSegment: ProjectedFinitePoint[] = [];

  points.forEach((pt, idx) => {
    if (pt.signalValue !== null && Number.isFinite(pt.signalValue)) {
      const projectedPt: ProjectedFinitePoint = {
        pt: { wavelengthNm: pt.wavelengthNm, signalValue: pt.signalValue },
        x: projectX(pt.wavelengthNm),
        y: projectY(pt.signalValue),
        idx,
      };
      finitePoints.push(projectedPt);
      currentSegment.push(projectedPt);
    } else if (currentSegment.length > 0) {
      segments.push(currentSegment);
      currentSegment = [];
    }
  });
  if (currentSegment.length > 0) {
    segments.push(currentSegment);
  }

  const xTicks = 4;
  const yTicks = 4;

  return (
    <div className="spectrum-chart-wrapper">
      <div className="spectrum-chart-meta">
        <span className={isLivePreview ? 'badge badge-live' : 'badge badge-authoritative'}>
          {isLivePreview ? 'Non-Authoritative Live Preview' : 'Authoritative Persisted Spectrum'}
        </span>
        <span className="spectrum-meta-text">
          {points.length} discrete pts · {minX.toFixed(2)}–{maxX.toFixed(2)} {xUnit}
          {isPartial ? ' (Partial)' : ''}
          {invalidSignalCount > 0 ? ` · ${invalidSignalCount} non-finite` : ''}
        </span>
      </div>

      <svg
        data-testid="spectrum-chart"
        className="spectrum-svg"
        viewBox={`0 0 ${VIEW_WIDTH} ${VIEW_HEIGHT}`}
        role="img"
        aria-label={`2D UV/Vis spectrum chart with ${points.length} discrete wavelength points`}
      >
        {/* Grid lines */}
        {Array.from({ length: yTicks + 1 }, (_, i) => {
          const frac = i / yTicks;
          const y = PAD_TOP + frac * plotHeight;
          const labelVal = maxY - frac * (spanY || 1);
          return (
            <g key={`y-${i}`}>
              <line
                x1={PAD_LEFT}
                y1={y}
                x2={VIEW_WIDTH - PAD_RIGHT}
                y2={y}
                className="chart-grid-line"
              />
              <text x={PAD_LEFT - 8} y={y + 4} textAnchor="end" className="chart-axis-tick">
                {spanY === 0 && i !== 2 ? '' : labelVal.toFixed(3)}
              </text>
            </g>
          );
        })}

        {Array.from({ length: xTicks + 1 }, (_, i) => {
          const frac = i / xTicks;
          const x = PAD_LEFT + frac * plotWidth;
          const labelVal = minX + frac * (spanX || 1);
          return (
            <g key={`x-${i}`}>
              <line
                x1={x}
                y1={PAD_TOP}
                x2={x}
                y2={VIEW_HEIGHT - PAD_BOTTOM}
                className="chart-grid-line"
              />
              <text
                x={x}
                y={VIEW_HEIGHT - PAD_BOTTOM + 16}
                textAnchor="middle"
                className="chart-axis-tick"
              >
                {spanX === 0 && i !== 2 ? '' : labelVal.toFixed(1)}
              </text>
            </g>
          );
        })}

        {/* Axes */}
        <line
          x1={PAD_LEFT}
          y1={PAD_TOP}
          x2={PAD_LEFT}
          y2={VIEW_HEIGHT - PAD_BOTTOM}
          className="chart-axis-line"
        />
        <line
          x1={PAD_LEFT}
          y1={VIEW_HEIGHT - PAD_BOTTOM}
          x2={VIEW_WIDTH - PAD_RIGHT}
          y2={VIEW_HEIGHT - PAD_BOTTOM}
          className="chart-axis-line"
        />

        {/* Axis labels */}
        <text
          x={PAD_LEFT + plotWidth / 2}
          y={VIEW_HEIGHT - 8}
          textAnchor="middle"
          className="chart-axis-label"
        >
          Wavelength ({xUnit})
        </text>
        <text
          x={16}
          y={PAD_TOP + plotHeight / 2}
          textAnchor="middle"
          transform={`rotate(-90 16 ${PAD_TOP + plotHeight / 2})`}
          className="chart-axis-label"
        >
          Signal ({yUnit})
        </text>

        {/* Discrete traces connecting contiguous finite points without interpolation across gaps */}
        {segments
          .filter((seg) => seg.length >= 2)
          .map((seg, segIdx) => (
            <polyline
              key={`seg-${segIdx}-${seg[0].idx}`}
              fill="none"
              points={seg.map((p) => `${p.x.toFixed(2)},${p.y.toFixed(2)}`).join(' ')}
              className="chart-trace"
            />
          ))}

        {/* Exact discrete coordinate markers */}
        {finitePoints.map(({ pt, x, y, idx }) => (
          <circle
            key={`${idx}-${pt.wavelengthNm}`}
            cx={x}
            cy={y}
            r={points.length <= 120 ? 2.5 : 1.5}
            className="chart-point"
            data-wavelength={String(pt.wavelengthNm)}
            data-signal={String(pt.signalValue)}
          >
            <title>{`${pt.wavelengthNm} ${xUnit}: ${pt.signalValue} ${yUnit}`}</title>
          </circle>
        ))}
      </svg>
    </div>
  );
}
